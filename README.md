# Warpgate Approval Tray

A **free, open-source, unofficial Windows companion app** for
[Warpgate](https://github.com/warp-tech/warpgate). Review your own pending login
requests from the system tray: compare the verification code, then approve once,
approve and remember for the server-provided duration, or reject.

Warpgate does the authentication and access control. This app provides a small
Windows interface for its user approval API. Thanks to the Warpgate maintainers
and contributors for building Warpgate and making it open source. This project
is independently maintained and is not affiliated with or endorsed by them.
Administrator approval requests are outside this app's scope.

## Download and run

1. Download [WarpgateApprovalTray-win-x64.zip](https://github.com/matticus1985/warpgate-approval-tray/releases/latest/download/WarpgateApprovalTray-win-x64.zip)
   from the [latest GitHub release](https://github.com/matticus1985/warpgate-approval-tray/releases/latest).
2. Extract the **whole ZIP** to a local folder. Keep its files together.
3. Run `WarpgateApprovalTray.exe`.
4. Enter your Warpgate **UI HTTPS origin**, for example `https://warpgate.example.com/`.
   Use the UI address, which can differ from the hostname used by PostgreSQL clients.
5. Sign in through the embedded Warpgate website using your normal sign-in method.
   The bottom bar shows whether the app is monitoring.
6. If your session expires, polling pauses and a sign-in window opens once.
   Sign in to resume. If monitoring stays paused, use **Check approvals now**.

Windows 10/11 **x64** and [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)
are required. The ZIP includes .NET; no .NET installation is needed to run it.
The app has no installer, automatic startup or update service. Release builds
are currently unsigned; Windows may show a publisher/reputation warning.
SHA-256 checksums are provided with each release.

Closing the main window hides it to the tray. Double-click the W icon to reopen
it, or use its menu to check requests, change the server, or **Exit**. Updating:
exit the app, extract the new release into a new folder, and run it. Your browser
profile is stored separately and survives updates.

## Review a request

Initiate a controlled client connection that requires your own Warpgate approval.
While signed in, the app polls every five seconds and shows the verification code, protocol,
client address seen by Warpgate, and request time.

**Compare the code with the one shown by your connecting client before approving.**

- **Approve once** approves only the selected request (`scope: Once`).
- **Approve & remember for [duration]** appears only when Warpgate advertises a
  positive cache duration. It sends `scope: Target`. Warpgate may then admit
  matching connections to the same target during that window without another
  dialog. The duration comes from your server, not a local five-minute setting.
- **Reject** rejects only the selected request.
- Closing the dialog makes no decision. **Check approvals now** can redisplay
  requests you dismissed.

The app never submits a decision automatically. It does not offer AllTargets
approval. Approval buttons are disabled if the request has no verification code.
Expired or externally decided requests become unavailable. Before submitting,
the app rechecks the request state and, for remembered approvals, its cache duration.
A timed-out submission may have reached the server; check pending requests before
retrying. The app does not automatically retry decisions.

## Compatibility and limitations

The API contract was checked against **Warpgate v0.30.6**. Other versions need
validation. The app uses these user endpoints:

- `GET /@warpgate/api/auth/web-auth-requests`
- `GET /@warpgate/api/auth/state/{id}`
- `POST /@warpgate/api/auth/state/{id}/approve`
- `POST /@warpgate/api/auth/state/{id}/reject`

A real WebView2 session is used because discovering pending user requests requires
session authentication; a personal API token alone does not provide this flow.
OIDC sign-in redirects and popup windows use the shared WebView2 environment.
An HTTP 401 pauses background polling. If you were previously signed in, the
app opens one sign-in window using the same persistent WebView2 profile.
Closing it leaves polling paused. Use **Open Warpgate / sign in** to try again.
The tray listens for Warpgate's successful approval-list request after login,
then verifies the session in the main window before resuming. The sign-in
window has no polling timer. Network/server errors do not trigger a sign-in prompt.
The app does not implement native Windows broker or silent Warpgate-session
renewal. An existing Entra sign-in in the shared WebView2 profile may reduce
prompts, but this depends on tenant and Conditional Access policies.
Microsoft Entra sign-in has been exercised in one deployment; that does not prove
compatibility with every tenant's Conditional Access, broker or device policies.
The exact Windows/WebView2 runtime versions and Entra policies for that exercise
were not recorded, and it did not validate session-expiry recovery.
Other authentication methods and identity providers have not been comprehensively
tested. No certificate-validation bypass is provided.

Locally verified: Windows build/publish, sign-in in one deployment, authenticated
polling, request discovery/details, session persistence across restart, and visual
layout. Rejection was confirmed during manual testing. Automated checks cover
parsing, decision payloads, origin validation, session-expiry classification and
recovery-state transitions, repeated clicks, disappearance races and layout bounds.
Live remembered-approval reuse, prolonged hidden polling, Entra session-expiry and
recovery, Conditional Access behavior, sign-out, and sleep/resume still need manual
testing.
The API does not expose a target name in this request response, so none is shown.

The regular Warpgate website remains available in the main window. A small,
origin-restricted stylesheet adjusts its width/header wrapping for the embedded
window; identity-provider pages are untouched.

### PostgreSQL and DBeaver

DBeaver can create multiple physical connections. In DBeaver 26.2.5, **Show all
databases** opens a temporary database-discovery connection before the normal
connection. Separate editor/metadata connections can add more. Each connection
may require its own Once approval. Disabling Show all databases avoids the
bootstrap connection but limits browsing to the configured database. The explicit
remember option can reduce prompts for matching connections when enabled by the
Warpgate administrator. Some clients do not display the verification notice
clearly; only approve requests you can verify.

The displayed IP is the **client address seen by Warpgate**, not the target database.
Behind a TCP proxy it can be the proxy's internal address. Preserving the original
address requires coordinated proxy and Warpgate PROXY-protocol configuration,
with the listener restricted to trusted proxies. The tray displays the API value
unchanged. Always compare the code; a shared NAT or proxy IP does not identify a
particular workstation. Approving on the same machine that initiated a connection
does not establish independent MFA or device separation.

## Local data and security

The configured origin is stored in `%LOCALAPPDATA%\WarpgateApprovalTray\address.txt`.
WebView2 owns the session cookies and browser data under that directory's
`WebView2` subfolder. No API token is needed or stored in application settings.
The app does not log session credentials, API response bodies or decisions to disk.
**Never upload or share that browser profile**, including in bug reports.
Protect your Windows account and lock the workstation.

API bridge calls and responses are checked against the configured HTTPS origin;
fetch redirects are rejected and API calls are not cached. Normal TLS validation
is preserved. Monitoring pauses while the main WebView is on another origin,
including during identity-provider sign-in. Network/session errors appear in the
status bar; reopen Warpgate and sign in again when needed.

Changing servers closes old request dialogs and invalidates outstanding bridge
calls. It is not logout: browser cookies remain scoped by normal browser rules,
and switching back can reuse a previous session. Sign out in Warpgate before
switching if that is unwanted. To remove local data, exit the app and delete
`%LOCALAPPDATA%\WarpgateApprovalTray`.

## Build and test

Requires the **.NET 10 SDK**, Node.js for the bridge test, and NuGet access.
Run from the repository root in PowerShell:

```powershell
node tests/bridge.test.js
dotnet run --project tests/ContractTests -c Release
dotnet build -c Release
```

The .NET checks use an executable harness, not a `dotnet test` adapter. Preview a
synthetic approval dialog without contacting a server:

```powershell
dotnet run --project tests/ContractTests -c Release -- --preview
```

Build a self-contained release ZIP and checksum file:

```powershell
./scripts/Publish-Windows.ps1 -Version 0.1.2
```

Outputs are written to `artifacts/`. For a plain publish folder:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o ./publish
```

## License and credits

This companion app is free to use, modify and distribute under the
[Apache License 2.0](LICENSE). See [NOTICE](NOTICE).

- **Warpgate:** [warp-tech/warpgate](https://github.com/warp-tech/warpgate), maintained
  by its contributors. The adapted W icon comes from its v0.30.6 favicon; the
  original license and attribution are in [assets](assets/NOTICE.md).
- **Embedded browser:** [Microsoft WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).
  Distributed components retain their respective licenses and notices.
