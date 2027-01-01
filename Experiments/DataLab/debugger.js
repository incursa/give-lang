// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

(() => {
    "use strict";
    const el = id => document.getElementById(id);
    const programs = JSON.parse(el("packages").textContent);
    const samples = { quote: "4", outside: "4", serial: "4", postage: "Oslo\n Lima\nOslo\n", inventory: "  Apple\nPear\n\nApple\n  桃  ", hex: "Hello 🌍" };
    const sourceSlot = { id: 0, op: "Source", kind: "text", inputs: [], after: [], guards: [], callSites: [] };
    const stateNames = { input: "ok", start: "running", "cancel-request": "stopping" };
    const policy = {
        deferred: "Start only required work. A read used solely by an unselected branch never starts.",
        prefetch: "Start eligible reads early. Request cancellation when their last possible use disappears.",
        eager: "Start all work allowed by guards and serial prerequisites. Observe failures even after the result is available."
    };
    const descriptions = {
        waiting: "No start or settlement recorded yet.",
        running: "Started and awaiting settlement.",
        stopping: "Cancellation requested. Provider settlement is still pending.",
        canceled: "The active read acknowledged cancellation after its last use disappeared.",
        skipped: "Never started. The branch was not selected or its value was no longer needed.",
        blocked: "A required value, predicate or success prerequisite was unavailable."
    };
    let name, nodes, source, rows, report, frame, selected = 0;
    let generation = 0, demand, explanations = [];
    let history = [], cursor = -1, timer, following = true, running = false;

    function button(label, action) {
        const element = document.createElement("button");
        element.textContent = label;
        element.onclick = action;
        return element;
    }
    function link(id) {
        const item = button("#" + id, () => inspect(id));
        item.title = nodes[id].op;
        return item;
    }
    function links(ids) {
        return ids.flatMap(id => [" ", link(id)]);
    }
    function buildGraph() {
        const program = programs[name];
        nodes = [sourceSlot, ...program.graph.nodes];
        el("filename").textContent = name + ".msf";
        source = sourceView(el("source"), program.source, program.graph.nodes,
            ids => inspect(ids[(ids.indexOf(selected) + 1) % ids.length]));
        el("nodes").replaceChildren();
        rows = nodes.map(node => {
            const row = el("nodes").insertRow();
            row.insertCell().textContent = "#" + node.id;
            const op = button(node.op, () => inspect(node.id));
            op.setAttribute("aria-label", "Inspect #" + node.id + " " + node.op);
            row.insertCell().append(op);
            if (node.resource) {
                const resource = document.createElement("small");
                resource.textContent = node.resource;
                row.cells[1].append(resource);
            }
            row.insertCell().append(...(node.inputs.length ? links(node.inputs) : ["—"]));
            row.insertCell();
            row.insertCell();
            row.onclick = event => {
                if (!event.target.closest("button")) inspect(node.id);
            };
            return row;
        });
        el("source").scrollTop = el("graph").scrollTop = 0;
    }

    function detail(...items) {
        const group = document.createElement("span");
        group.append(...items);
        el("details").append(group);
    }
    function showDetails(node, event) {
        el("details").replaceChildren();
        detail("#" + node.id + " " + node.op + " · " + node.kind);
        if (node.span) {
            const locations = [source.location(node.span, false)];
            if (node.callSites.length) locations.push(" called from ",
                ...node.callSites.flatMap(span => [source.location(span, true), " "]));
            detail(...locations);
        } else detail("Host input");
        if (node.resource) detail("input." + node.resource);
        if (node.literal != null) detail("Literal " + node.literal);
        if (node.op === "Select") {
            const [condition, yes, no] = node.inputs;
            detail("If ", link(condition), " then ", link(yes), " else ", link(no));
        } else if (node.inputs.length) detail("Inputs", ...links(node.inputs));
        for (const guard of node.guards) detail("Guard ", link(Math.abs(guard)), guard > 0 ? " true" : " false");
        if (node.after.length) detail("After success", ...links(node.after));

        const trail = el("explain");
        trail.replaceChildren();
        for (const item of history.slice(0, cursor + 1)) {
            if (item.id !== node.id) continue;
            const jump = button(item.kind, () => seek(item.index));
            jump.title = "Event " + (item.index + 1);
            if (item.index === cursor) jump.setAttribute("aria-current", "step");
            trail.append(jump);
        }
        const message = document.createElement("span");
        const state = rows[node.id].dataset.state;
        message.textContent = event?.error ?? (event?.preview != null ? "Preview " + display(node, event.preview)
            : descriptions[state] ?? "");
        trail.append(message);

        const current = history[cursor];
        const focus = current?.id === node.id ? current : event;
        const reason = el("why");
        reason.replaceChildren();
        if (focus) {
            const explanation = explanations[focus.index];
            // An inspected terminal value should also show why work began.
            if (focus.kind === "ok" && current !== focus) {
                const start = history.find(e => e.id === node.id && e.kind === "start");
                if (start) reason.append(explanations[start.index].reason + " ");
            }
            reason.append(explanation.reason);
            if (explanation.dependencies.length) reason.append(" Dependencies", ...links(explanation.dependencies));
        } else if (current) {
            reason.append(waitReason(node, nodes, history.slice(0, cursor + 1), demand, programs[name].graph.result));
        }
    }
    function display(node, value) {
        return node.kind === "text" ? JSON.stringify(value) : value;
    }

    // Reduce only the selected prefix. Publication and drain describe the scope,
    // so neither overwrites the result producer's own state or preview.
    function render() {
        const current = history[cursor];
        const states = [];
        let peak = 0, published;
        const failures = [];
        for (const event of history.slice(0, cursor + 1)) {
            peak = Math.max(peak, event.live);
            if (event.kind === "publish") published = event;
            else if (event.kind !== "drain") states[event.id] = event;
            if (event.kind === "failed") failures.push("#" + event.id + " " + nodes[event.id].op + " · " + event.error);
        }
        const drained = current?.kind === "drain";
        const status = !current ? (running ? "Running" : "Ready")
            : failures.length || (drained && report && !report.success) ? "Failed"
            : drained ? "Succeeded" : published ? "Published" : "Running";
        el("status").textContent = status;
        el("status").className = status.toLowerCase();
        el("history").hidden = following;
        el("phase").textContent = !current ? "" : drained ? "Drained"
            : published ? "Observing remaining work" : failures.length ? "Settling remaining work" : "Waiting for result";
        el("json").disabled = !report;
        const canceled = history.find(e => e.kind === "canceled" && nodes[e.id].resource === "bulkRate");
        el("show-cancel").hidden = !canceled;
        el("show-cancel").onclick = canceled ? () => seek(canceled.index, false, true) : null;
        el("error").textContent = failures.join("\n");
        el("result").textContent = published ? ((report?.result ?? published.preview) || '""') : "—";
        el("live").textContent = current?.live ?? 0;
        el("peak").textContent = peak;
        el("timeline").max = Math.max(history.length - 1, 0);
        el("timeline").value = Math.max(cursor, 0);
        el("timeline").disabled = el("events").disabled = !current;
        el("events").selectedIndex = cursor;
        el("counter").textContent = current ? "Event " + (cursor + 1) + " / " + history.length : "Event —";
        el("first").disabled = el("prev").disabled = cursor < 1;
        el("last").disabled = following;
        el("next").disabled = cursor === history.length - 1;
        el("play").disabled = history.length < 2;

        rows.forEach((row, id) => {
            const event = states[id];
            const state = stateNames[event?.kind] ?? event?.kind ?? "waiting";
            const preview = event?.preview != null ? display(nodes[id], event.preview) : event?.error ?? "—";
            row.dataset.state = row.cells[3].textContent = state;
            row.cells[4].textContent = row.cells[4].title = preview;
            row.classList.toggle("selected", selected === id);
            row.cells[1].firstChild.setAttribute("aria-pressed", String(selected === id));
        });
        source.highlight(nodes[selected]);
        showDetails(nodes[selected], states[selected]);
        const area = el("graph").getBoundingClientRect();
        const box = rows[selected].getBoundingClientRect();
        // Keep early suppliers visible together when jumping back from drain.
        if (selected <= 2) el("graph").scrollTop = 0;
        else if (box.top < area.top + 35 || box.bottom > area.bottom)
            el("graph").scrollTop += box.top - area.top - area.height / 2;
    }

    function playback(play) {
        clearInterval(timer);
        timer = null;
        const action = play ? "Pause history" : "Play history";
        el("play").title = action;
        el("play").setAttribute("aria-label", action);
        el("play").querySelector("path").setAttribute("d", play ? "M4 3h4v14H4z M12 3h4v14h-4z" : "M4 2 18 10 4 18Z");
        if (play) timer = setInterval(() => seek(cursor + 1, true), 480);
    }
    function inspect(id) {
        playback(false);
        selected = id;
        render();
    }
    function seek(index, playing = false, hold = false) {
        cursor = index;
        following = !hold && index === history.length - 1;
        if (!playing || following) playback(false);
        selected = history[index]?.id ?? 0;
        render();
    }
    function observe(event) {
        explanations.push(explainEvent(event, nodes, history, demand, programs[name].graph.result));
        history.push(event);
        const title = event.kind.charAt(0).toUpperCase() + event.kind.slice(1);
        const item = new Option(title + " · #" + event.id, event.index);
        item.title = nodes[event.id].op;
        el("events").add(item);
        if (following) {
            cursor = event.index;
            selected = event.id;
        }
        // Paint a synchronous burst once, leaving every event individually selectable.
        frame ??= requestAnimationFrame(() => { frame = null; render(); });
    }
    // A superseded invocation still owns and drains its providers. Only the
    // current invocation can append events or publish a report into this view.
    function reset(starting = false) {
        ++generation;
        cancelAnimationFrame(frame);
        frame = null;
        running = starting;
        demand = el("demand").value;
        el("policy").textContent = policy[demand];
        report = null;
        explanations = [];
        history = [];
        el("trace").value = "";
        el("events").replaceChildren();
        el("run").disabled = starting;
        seek(-1);
    }
    async function run() {
        reset(true);
        const token = generation;
        try {
            const { graph, wasm } = programs[name];
            const bytes = Uint8Array.from(atob(wasm), c => c.charCodeAt(0));
            const result = await globalThis.runData(bytes, graph, el("input").value, {
                rate: el("rate").value, delay: el("delay").valueAsNumber, fail: el("fail").checked,
                demand, observe: event => { if (token === generation) observe(event); }
            });
            if (token !== generation) return;
            report = result;
            render();
        } catch (error) {
            if (token !== generation) return;
            el("error").textContent = error.message;
            el("status").textContent = "Failed";
            el("status").className = "failed";
        } finally {
            if (token === generation) {
                cancelAnimationFrame(frame);
                frame = null;
                running = false;
                el("run").disabled = false;
            }
        }
    }

    // Run JSON always describes one complete invocation, independently of
    // the selected history position. Assemble on demand to avoid extra copies.
    const dialog = document.querySelector("dialog");
    el("json").onclick = () => {
        if (!report) return;
        const { graph, source } = programs[name];
        el("trace").value = JSON.stringify({ source, graph, report, demand, explanations }, null, 2);
        el("feedback").textContent = "";
        dialog.showModal();
    };
    el("close").onclick = () => dialog.close();
    dialog.onclose = () => { el("trace").value = ""; };
    el("copy").onclick = async () => {
        const token = generation;
        try {
            await navigator.clipboard.writeText(el("trace").value);
            if (token === generation && dialog.open) el("feedback").textContent = "JSON copied";
        } catch {
            if (token !== generation || !dialog.open) return;
            el("trace").focus();
            el("trace").select();
            el("feedback").textContent = "Copy the selected text using your device’s Copy command.";
        }
    };

    function runIfValid() {
        if (el("controls").reportValidity()) run();
        else reset();
    }
    function switchExample() {
        const previous = name;
        name = el("example").value;
        const quotes = ["quote", "outside", "serial"];
        if (!quotes.includes(name) || !quotes.includes(previous)) el("input").value = samples[name];
        el("input").rows = samples[name].split("\n").length;
        el("outside").hidden = name !== "outside";
        el("postage").hidden = name !== "postage";
        const reads = programs[name].graph.nodes.some(n => n.op === "ReadText");
        for (const id of ["rate", "delay", "fail"]) el(id).disabled = !reads;
        buildGraph();
        runIfValid();
    }

    el("first").onclick = () => seek(0);
    el("prev").onclick = () => seek(cursor - 1);
    el("next").onclick = () => seek(cursor + 1);
    el("last").onclick = () => seek(history.length - 1);
    el("timeline").oninput = () => seek(el("timeline").valueAsNumber);
    el("events").onchange = () => seek(el("events").selectedIndex);
    el("play").onclick = () => {
        if (!timer && cursor === history.length - 1) seek(0);
        playback(!timer);
    };
    el("controls").onsubmit = event => { event.preventDefault(); run(); };
    el("controls").oninput = event => { if (event.target.tagName !== "SELECT") reset(); };
    el("demand").onchange = runIfValid;
    el("example").onchange = switchExample;
    if (typeof WebAssembly === "undefined" || !globalThis.runData || !globalThis.applyText) {
        for (const control of document.querySelectorAll("nav button, nav select, nav input")) control.disabled = true;
        el("runtime").textContent = "Runtime unavailable";
        el("error").textContent = "Enable WebAssembly and open the built Data Lab file.";
        return;
    }
    el("runtime").textContent = "WebAssembly · Offline";
    el("runtime").className = "ready";
    el("settings").disabled = false;
    switchExample();
})();
