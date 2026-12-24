using System.Text.Json;
using WarpgateApprovalTray;
internal static class Tests {
[STAThread] static void Main(string[] args) {
Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
Application.EnableVisualStyles();
int count = 0;
void Check(bool ok) { if (!ok) throw new Exception("Contract check failed: " + count); count++; }
var item = JsonSerializer.Deserialize<Approval>("""{"id":"11111111-1111-1111-1111-111111111111","protocol":"SSH","address":null,"started":"2026-12-02T09:00:00Z","identification_string":"alpha beta","state":"WebUserApprovalNeeded"}""", new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
Check(item.Identification_String == "alpha beta"); Check(item.Address == null); Check(item.Started.Year == 2026); Check(item.State == "WebUserApprovalNeeded");
foreach (var value in new[] { "http://example.com", "https://user:pass@example.com", "https://example.com/path", "https://example.com/?q=x", "https://example.com/#fragment", "garbage" }) Check(!TrayWindow.TryOrigin(value, out _));
Check(TrayWindow.TryOrigin("https://example.com:8443", out var origin) && origin!.Port == 8443);
Check(SessionHealth.Classify(200) == SessionState.Monitoring);
Check(SessionHealth.Classify(401) == SessionState.AuthenticationRequired);
foreach (var status in new[] { 0, 403, 404, 500 })
    Check(SessionHealth.Classify(status) == SessionState.Unavailable);
var recovery = new SessionRecovery();
Check(recovery.CanPoll);
Check(!recovery.Observe(503) && recovery.CanPoll);
Check(!recovery.HasAuthenticatedSession);
Check(!recovery.Observe(401));
Check(!recovery.CanPoll);
Check(recovery.State == SessionState.AuthenticationRequired);
Check(!recovery.Observe(401));
Check(!recovery.Observe(200));
Check(recovery.State == SessionState.Monitoring);
Check(recovery.HasAuthenticatedSession);
Check(recovery.Observe(401));
Check(recovery.State == SessionState.AuthenticationRequired);
Check(!recovery.CanPoll);
recovery.BeginSignIn();
Check(recovery.State == SessionState.SigningIn);
Check(!recovery.CanPoll);
Check(!recovery.Observe(401));
recovery.SignInWindowClosed();
Check(recovery.State == SessionState.AuthenticationRequired);
Check(!recovery.CanPoll);
Check(!recovery.Observe(401));
Check(!recovery.Observe(500));
Check(recovery.IsRequired && !recovery.CanPoll);
Check(!recovery.Observe(401));
Check(!recovery.Observe(200));
Check(recovery.CanPoll);
Check(recovery.State == SessionState.Monitoring);
Check(recovery.Observe(401));
recovery.Reset();
Check(recovery.CanPoll);
Check(!recovery.IsRequired);
Check(recovery.State == SessionState.Unavailable);
Check(!recovery.HasAuthenticatedSession);
Check(!recovery.Observe(401));
Check(recovery.State == SessionState.AuthenticationRequired);
recovery.BeginSignIn();
Check(!recovery.Observe(503) && !recovery.CanPoll);
Check(!recovery.Observe(200) && recovery.CanPoll);
Check(recovery.State == SessionState.Monitoring);
Check(recovery.HasAuthenticatedSession);
recovery.SignInWindowClosed();
Check(recovery.CanPoll);
var gateway = new Uri("https://gateway.test:8443/");
const string approvals = "https://gateway.test:8443/@warpgate/api/auth/web-auth-requests";
Check(SessionHealth.IsApprovalSuccess(gateway, "GET", approvals, 200));
foreach (var code in new[] { 0, 204, 302, 401, 403, 500 })
    Check(!SessionHealth.IsApprovalSuccess(gateway, "GET", approvals, code));
Check(!SessionHealth.IsApprovalSuccess(gateway, "POST", approvals, 200));
foreach (var url in new[] { approvals + "/stream", approvals.Replace("https:", "http:"),
    approvals.Replace("8443", "8444"), approvals.Replace("gateway.test", "gateway.test.example"),
    approvals.Replace("gateway.test", "user@gateway.test"), "https://gateway.test:8443/@warpgate/api/info", "invalid" })
    Check(!SessionHealth.IsApprovalSuccess(gateway, "GET", url, 200));
using (var signInWindow = new SignInWindow(new Uri("https://example.com/"), null!, _ => { }, _ => { }))
{
    Check(signInWindow.TopMost);
    Check(signInWindow.StartPosition == FormStartPosition.CenterScreen);
}
var mutexName = $@"Local\WarpgateApprovalTray.ContractTests.{Guid.NewGuid():N}";
var firstInstance = SingleInstanceLock.TryAcquire(mutexName);
Check(firstInstance is not null);
Check(SingleInstanceLock.TryAcquire(mutexName) is null);
firstInstance!.Dispose();
using var secondInstance = SingleInstanceLock.TryAcquire(mutexName);
Check(secondInstance is not null);
if (args.Contains("--preview")) {
    Application.Run(new ApprovalDialog(item with { Identification_String = "AB12", Protocol = "PostgreSQL", Address = "192.0.2.10", WebApprovalCachingGraceSeconds = 300 }, (_, _) => Task.FromResult<string?>("Preview only. No request was submitted.")));
    return;
}
var cached = JsonSerializer.Deserialize<Approval>("""{"id":"test","protocol":"PostgreSQL","started":"2026-12-02T09:00:00Z","identification_string":"AB12","web_approval_caching_grace_seconds":300}""", new JsonSerializerOptions {PropertyNameCaseInsensitive = true})!;
Check(cached.CanRemember && cached.WebApprovalCachingGraceSeconds == 300);
Check(!item.CanRemember); Check(!(item with {WebApprovalCachingGraceSeconds = 0}).CanRemember);
Check(!(item with {WebApprovalCachingGraceSeconds = -1}).CanRemember);
Check(Decisions.Duration(300) == "5 minutes"); Check(Decisions.Duration(60) == "1 minute"); Check(Decisions.Duration(90) == "90 seconds");
Check(JsonSerializer.Serialize(Decisions.Body(Decision.Once)) == "{\"scope\":\"Once\"}");
Check(JsonSerializer.Serialize(Decisions.Body(Decision.RememberTarget)) == "{\"scope\":\"Target\"}");
Check(Decisions.Body(Decision.Reject) == null);
var rememberCalls = 0;
using (var remembered = new ApprovalDialog(cached, (_, d) => { rememberCalls++; Check(d == Decision.RememberTarget); return Task.FromResult<string?>("test error"); })) {
    var method = typeof(ApprovalDialog).GetMethod("ActAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    ((Task)method.Invoke(remembered, new object[] {Decision.RememberTarget})!).GetAwaiter().GetResult();
}
Check(rememberCalls == 1);
var calls = 0;
var completion = new TaskCompletionSource<string?>();
using var dialog = new ApprovalDialog(item with {WebApprovalCachingGraceSeconds = 300}, (_, d) => { Check(d == Decision.RememberTarget); calls++; return completion.Task; });
var act = typeof(ApprovalDialog).GetMethod("ActAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
var first = (Task)act.Invoke(dialog, new object[] {Decision.RememberTarget})!;
((Task)act.Invoke(dialog, new object[] {Decision.Once})!).GetAwaiter().GetResult();
Check(calls == 1);
dialog.MarkUnavailable();
completion.SetResult("HTTP 404"); first.GetAwaiter().GetResult();
var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
Check(!((Button)typeof(ApprovalDialog).GetField("approve",flags)!.GetValue(dialog)!).Enabled);
Check(!((Button)typeof(ApprovalDialog).GetField("reject",flags)!.GetValue(dialog)!).Enabled);
Check(!((Button)typeof(ApprovalDialog).GetField("remember",flags)!.GetValue(dialog)!).Enabled);
using (var layout = new ApprovalDialog(item with { Address = "2001:db8:1234:5678:1234:5678:1234:5678", WebApprovalCachingGraceSeconds = 300 }, (_, _) => Task.FromResult<string?>(null))) {
    layout.Show(); layout.PerformLayout();
    void CheckBounds(Control parent) {
        foreach (Control child in parent.Controls) {
            Check(child.Left >= 0 && child.Top >= 0 && child.Right <= parent.ClientSize.Width && child.Bottom <= parent.ClientSize.Height);
            CheckBounds(child);
        }
    }
    CheckBounds(layout);
    Check(!layout.Controls.OfType<ScrollableControl>().Any(c => c.HorizontalScroll.Visible || c.VerticalScroll.Visible));
    layout.Close();
}
Console.WriteLine($"{count} contract checks passed (including repeated-click and disappearance race).");
} }
