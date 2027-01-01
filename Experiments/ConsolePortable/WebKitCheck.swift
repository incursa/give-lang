// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import AppKit
import WebKit

// Exercise the generated offline file in a fresh, ephemeral WebKit session.
guard CommandLine.arguments.count == 2 else {
    print("Expected a path to the generated Welcome.html")
    exit(2)
}
let app = NSApplication.shared
app.setActivationPolicy(.prohibited)
let config = WKWebViewConfiguration()
config.websiteDataStore = WKWebsiteDataStore.nonPersistent()
let view = WKWebView(frame: NSRect(x: 0, y: 0, width: 320, height: 800), configuration: config)
let page = try String(contentsOfFile: CommandLine.arguments[1], encoding: .utf8)
view.loadHTMLString(page, baseURL: nil)
var phase = 0
func poll() {
    view.evaluateJavaScript("""
    (()=>{const element = id=>document.getElementById(id);
    if(!element("log")) return "";
    const log=element("log").textContent;
    if(\(phase)===0 && log==="Name? " && !element("name").disabled){
      document.querySelector("form").requestSubmit();return "sent";
    }
    if(\(phase)===1 && element("status").textContent==="Program exited with status 0"){
      if(log!=="Name? 👩🏽‍💻é\\nCharacters: 2\\nCells: 3\\n")return "bad "+log;
      element("color").click();element("again").click();return "again";
    }
    if(document.documentElement.scrollWidth>innerWidth)return "horizontal overflow";
    if(\(phase)===2 && log==="Name? " && !element("name").disabled){
      element("name").value=""; document.querySelector("form").requestSubmit();return "sent";
    }
    if(\(phase)===3 && element("status").textContent==="Program exited with status 0"){
      if(log!=="Name? \\nCharacters: 0\\nCells: 0\\n")return "blank line "+log;
      element("again").click();return "again";
    }
    if(\(phase)===4 && log==="Name? " && !element("name").disabled){
      element("name").value="<b>🪁</b>";document.querySelector("form").requestSubmit();return "sent";
    }
    if(\(phase)===5 && element("status").textContent==="Program exited with status 0"){
      if(element("log").querySelector("b")||log!=="Name? <b>🪁</b>\\nCharacters: 8\\nCells: 9\\n")return "literal "+log;
      element("again").click();return "again";
    }
    if(\(phase)===6 && log==="Name? " && !element("end").disabled){element("end").click();return "end";}
    if(\(phase)===7 && element("status").textContent==="Program exited with status 1" && log==="Name? No input\\n")return "done";
    return element("status").textContent})()
    """) { value, error in
        if let error = error {print(error); exit(1)}
        let s = value as? String ?? ""
        if s == "done" {print("PASS WebKit offline prompt, narrow view, Unicode, blank line, literal markup, restart and EOF");exit(0)}
        if ["sent","again","end"].contains(s){phase += 1}
        else if !s.isEmpty {print(s);exit(1)}
        DispatchQueue.main.asyncAfter(deadline:.now()+0.08){poll()}
    }
}
DispatchQueue.main.asyncAfter(deadline:.now()+0.2){poll()}
DispatchQueue.main.asyncAfter(deadline:.now()+15){ print("Timed out",phase);exit(1) }
app.run()
