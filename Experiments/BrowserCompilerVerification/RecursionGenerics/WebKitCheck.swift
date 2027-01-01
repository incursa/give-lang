// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import AppKit
import WebKit

// Run the same offline worker as Chromium in the system WebKit, without a
// Safari profile, an HTTP service or a dependency on Safari's automation UI.
guard CommandLine.arguments.count == 2 else { exit(2) }
let page = URL(fileURLWithPath: CommandLine.arguments[1])
let app = NSApplication.shared
app.setActivationPolicy(.prohibited)
let config = WKWebViewConfiguration()
config.websiteDataStore = .nonPersistent()
let view = WKWebView(frame: NSRect(x: 0, y: 0, width: 800, height: 600), configuration: config)
view.loadFileURL(page, allowingReadAccessTo: page)

func poll() {
    view.evaluateJavaScript("window.report || ''") { value, error in
        if let error { print(error); exit(1) }
        if let result = value as? String, !result.isEmpty {
            print(result)
            exit(0)
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { poll() }
    }
}

DispatchQueue.main.asyncAfter(deadline: .now() + 0.2) { poll() }
DispatchQueue.main.asyncAfter(deadline: .now() + 180) {
    print("Timed out waiting for the WebKit worker")
    exit(1)
}
app.run()
