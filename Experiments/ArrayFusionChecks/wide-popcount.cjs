// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

const fs = require("node:fs");
const assert = require("node:assert/strict");

// Extend the selected-lane index without changing any lane or adding a
// dependency on the word. Keep the loop bound and enclosing plans intact.
const pkg = JSON.parse(fs.readFileSync("selected.json", "utf8"));
const plans = pkg.bodies.map(body => body.exports[0].plan)
    .filter(plan => plan.steps.some(s => s.activity.name === "BitAt"));
assert.equal(plans.length, 1);
const [plan] = plans;
const bit = plan.steps.find(s => s.activity.name === "BitAt").activity;
const width = 40960;
const start = bit.id;
const shift = id => id < start ? id : id + width;
const tail = plan.steps.splice(start - 1);
let position = bit.inputs[1];
for (const { activity } of tail) {
    activity.id = shift(activity.id);
    activity.inputs = activity.inputs.map(shift);
}
for (let id = start; id < start + width; ++id) {
    plan.steps.push({ activity: { ...bit, id, name: "BitOr", type: "int",
        inputs: [position, position] }, previous: null });
    position = id;
}
bit.inputs[1] = position;
plan.steps.push(...tail);
plan.result = shift(plan.result);
plan.roots = plan.roots.map(shift);
fs.writeFileSync("wide-selected-lanes.json", JSON.stringify(pkg));

// x ^ x selects lane zero every time, so popcount would erase duplicates.
plan.steps[position - 1].activity.name = "BitXor";
fs.writeFileSync("wide-repeated-lanes.json", JSON.stringify(pkg));
