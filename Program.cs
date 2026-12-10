using System.Text.Json;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace WarpgateApprovalTray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var instanceLock = SingleInstanceLock.TryAcquire(@"Local\WarpgateApprovalTray");
        if (instanceLock is null)
        {
            MessageBox.Show("Warpgate Approval Tray is already running.", "Warpgate Approval Tray");
            return;
        }
        Application.Run(new TrayWindow());
    }
}

internal sealed class SingleInstanceLock : IDisposable
{
    private readonly Mutex mutex;

    private SingleInstanceLock(Mutex mutex) => this.mutex = mutex;

    internal static SingleInstanceLock? TryAcquire(string name)
    {
        var mutex = new Mutex(true, name, out var createdNew);
        if (createdNew) return new SingleInstanceLock(mutex);
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        try { mutex.ReleaseMutex(); }
        finally { mutex.Dispose(); }
    }
}

internal static class Branding
{
    internal static readonly Icon Icon = new(typeof(Branding).Assembly.GetManifestResourceStream("WarpgateApprovalTray.assets.warpgate.ico")!);
}

internal sealed class TrayWindow : Form
{
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly Label status = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 8, 12, 8), Text = "Starting..." };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 5000 };
    private readonly NotifyIcon tray = new() { Icon = Branding.Icon, Text = "Warpgate approvals", Visible = true };
    private readonly Dictionary<string, TaskCompletionSource<ApiResult>> pending = new();
    private readonly Dictionary<string, ApprovalDialog> dialogs = new();
    private readonly HashSet<string> dismissed = new();
    private readonly SessionRecovery sessionRecovery = new();
    private readonly string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WarpgateApprovalTray");
    private CoreWebView2Environment? environment;
    private SignInWindow? signInWindow;
    private Uri? origin;
    private bool exiting;
    private bool busy;
    private int generation;

    public TrayWindow()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Icon = Branding.Icon;
        Text = "Warpgate Approval Tray";
        Size = new Size(1000, 720);
        MinimumSize = new Size(600, 450);
        Controls.Add(browser);
        Controls.Add(status);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Warpgate / sign in", null, (_, _) => {
            ShowWindow();
            if (sessionRecovery.HasAuthenticatedSession && sessionRecovery.IsRequired) OpenSignInWindow();
        });
        menu.Items.Add("Check approvals now", null, async (_, _) => { dismissed.Clear(); await PollAsync(); });
        menu.Items.Add("Change Warpgate address", null, async (_, _) => await ChangeAddressAsync());
        menu.Items.Add("Exit", null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ShowWindow();
        timer.Tick += async (_, _) => await PollAsync();
        Shown += async (_, _) => await StartAsync();
        FormClosing += (_, e) => { if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        FormClosed += (_, _) => { signInWindow?.Close(); timer.Stop(); tray.Visible = false; tray.Dispose(); browser.Dispose(); };
    }

    private void ShowWindow() { Show(); WindowState = FormWindowState.Normal; Activate(); }

    private async Task StartAsync()
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var webViewEnvironment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(dataDir, "WebView2"));
            environment = webViewEnvironment;
            await browser.EnsureCoreWebView2Async(webViewEnvironment);
            browser.CoreWebView2.WebMessageReceived += OnWebMessage;
            browser.CoreWebView2.Settings.IsNonClientRegionSupportEnabled = false;
            SignInWindow.AttachPopupHandler(browser.CoreWebView2, webViewEnvironment, this, message => status.Text = message);
            browser.CoreWebView2.NavigationCompleted += async (_, _) => {
                try { await FitGatewayPageAsync(); }
                catch { status.Text = "Page changed while adjusting layout. Monitoring will retry."; }
                await PollAsync();
            };
            var config = Path.Combine(dataDir, "address.txt");
            if (File.Exists(config) && TryOrigin(File.ReadAllText(config).Trim(), out var saved)) origin = saved;
            if (origin is null) await ChangeAddressAsync(); else Navigate();
            timer.Start();
        }
        catch (Exception ex) { status.Text = "Startup failed: " + ex.Message; MessageBox.Show(this, ex.Message, "Could not start WebView2"); }
    }

    internal static bool TryOrigin(string input, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(u.UserInfo) || u.AbsolutePath != "/" || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) return false;
        uri = new Uri(u.GetLeftPart(UriPartial.Authority) + "/");
        return true;
    }

    private async Task ChangeAddressAsync()
    {
        using var form = new Form { Text = "Warpgate address", Icon = Branding.Icon,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimizeBox = false, MaximizeBox = false };
        var layout = new TableLayoutPanel { AutoSize = true, Padding = new Padding(24), ColumnCount = 1, Width = 560 };
        var label = new Label { AutoSize = true, MaximumSize = new Size(500, 0), Text = "Enter the Warpgate HTTPS origin, without a path." };
        var box = new TextBox { Width = 500, Margin = new Padding(0, 12, 0, 16), Text = origin?.ToString() ?? "https://" };
        var ok = new Button { Text = "Save", AutoSize = true, MinimumSize = new Size(110, 36), Anchor = AnchorStyles.Right };
        Uri? value = null;
        ok.Click += (_, _) => {
            if (!TryOrigin(box.Text.Trim(), out value)) { MessageBox.Show(form, "Enter an HTTPS origin without a path, query or credentials."); return; }
            form.DialogResult = DialogResult.OK;
        };
        layout.Controls.Add(label); layout.Controls.Add(box); layout.Controls.Add(ok);
        form.Controls.Add(layout); form.AcceptButton = ok;
        if (form.ShowDialog(this) != DialogResult.OK) return;
        generation++;
        sessionRecovery.Reset();
        signInWindow?.Close();
        foreach (var task in pending.Values) task.TrySetException(new InvalidOperationException("Warpgate address changed."));
        origin = value;
        await File.WriteAllTextAsync(Path.Combine(dataDir, "address.txt"), origin!.ToString());
        foreach (var dialog in dialogs.Values.ToArray()) dialog.Close();
        dialogs.Clear(); dismissed.Clear(); Navigate();
    }

    private void Navigate() { if (origin is not null) browser.CoreWebView2.Navigate(new Uri(origin, "/@warpgate/").ToString()); }
    private bool OnOrigin(string? url) => origin is not null && Uri.TryCreate(url, UriKind.Absolute, out var actual) &&
        string.Equals(origin.Scheme, actual.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(origin.Host, actual.Host, StringComparison.OrdinalIgnoreCase) && origin.Port == actual.Port;

    private async Task FitGatewayPageAsync()
    {
        if (!OnOrigin(browser.Source?.ToString())) return;
        var expectedOrigin = JsonSerializer.Serialize(origin!.GetLeftPart(UriPartial.Authority));
        await browser.CoreWebView2.ExecuteScriptAsync($$"""
        (() => {
            if (location.origin !== {{expectedOrigin}} ||
                !['/@warpgate', '/@warpgate/'].includes(location.pathname)) return;
            if (document.getElementById('tray-viewport-layout')) return;
            const style = document.createElement('style');
            style.id = 'tray-viewport-layout';
            style.textContent = `
                /* 100vw includes the vertical scrollbar; 100% uses available width. */
                #app > .container { max-width: 100% !important; min-width: 0; }
                #app > .container > .d-flex { flex-wrap: wrap; gap: 12px; }
                #app > .container main { min-width: 0; }
                #app .target-item { min-width: 0; }
                #app .target-item > small { min-width: 0; overflow-wrap: anywhere; }
            `;
            document.head.appendChild(style);
        })();
        """);
    }

    private async Task PollAsync()
    {
        if (busy || origin is null || browser.CoreWebView2 is null) return;
        if (!OnOrigin(browser.Source?.ToString())) { status.Text = "Sign in to Warpgate to monitor approvals."; return; }
        busy = true;
        try
        {
            var epoch = generation;
            var response = await ApiAsync("GET", "/@warpgate/api/auth/web-auth-requests");
            if (epoch != generation || IsDisposed) return;
            ObserveSessionStatus(response.Status);
            if (sessionRecovery.State == SessionState.AuthenticationRequired)
            {
                status.Text = sessionRecovery.HasAuthenticatedSession
                    ? "Warpgate session expired. Use the tray menu to sign in again."
                    : "Sign in to Warpgate in this window to monitor approvals.";
                return;
            }
            if (sessionRecovery.State == SessionState.SigningIn) { status.Text = "Signing in to Warpgate. Monitoring will resume automatically."; return; }
            if (sessionRecovery.State == SessionState.Unavailable) { status.Text = $"Not monitoring (HTTP {response.Status}). Check your connection."; return; }
            var requests = response.Body.Deserialize<List<Approval>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (requests is null) throw new InvalidOperationException("Unexpected API response.");
            status.Text = $"Monitoring approvals · {requests.Count} pending · checked {DateTime.Now:t}";
            var current = requests.Where(x => Guid.TryParse(x.Id, out _)).Select(x => x.Id).ToHashSet();
            dismissed.RemoveWhere(id => !current.Contains(id));
            foreach (var pair in dialogs.ToArray()) if (!current.Contains(pair.Key)) pair.Value.MarkUnavailable();
            foreach (var item in requests.Where(x => current.Contains(x.Id)))
            {
                if (dialogs.ContainsKey(item.Id) || dismissed.Contains(item.Id)) continue;
                var dialog = new ApprovalDialog(item, (id, accept) => epoch == generation ? DecideAsync(id, accept, item.WebApprovalCachingGraceSeconds) : Task.FromResult<string?>("Warpgate address changed."));
                dialogs[item.Id] = dialog;
                dialog.FormClosed += (_, _) => { dialogs.Remove(item.Id); dismissed.Add(item.Id); };
                dialog.Show();
                tray.ShowBalloonTip(3000, "Warpgate approval", "Review the pending sign-in request.", ToolTipIcon.Info);
            }
        }
        catch (Exception ex) { status.Text = "Monitoring unavailable: " + ex.Message; }
        finally { busy = false; }
    }

    private async Task<string?> DecideAsync(string id, Decision decision, long? displayedGraceSeconds)
    {
        if (!Guid.TryParse(id, out var parsed)) return "Invalid request ID.";
        try
        {
            var epoch = generation;
            var current = await ApiAsync("GET", $"/@warpgate/api/auth/state/{parsed:D}");
            if (epoch != generation) return "Warpgate address changed.";
            if (current.Status == 401) { ObserveSessionStatus(current.Status); return "Your Warpgate session expired. Sign in again to continue."; }
            if (current.Status != 200) return "The request is no longer available. Refresh pending requests.";
            var state = current.Body.Deserialize<Approval>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (state?.State != "WebUserApprovalNeeded") return "This request is no longer awaiting your approval.";
            if (decision == Decision.RememberTarget &&
                (!state.CanRemember || state.WebApprovalCachingGraceSeconds != displayedGraceSeconds))
                return "The cache duration changed or caching was disabled. Close this dialog and use Check approvals now to review it again.";
            var result = await ApiAsync("POST", $"/@warpgate/api/auth/state/{parsed:D}/" +
                (decision == Decision.Reject ? "reject" : "approve"), Decisions.Body(decision));
            if (result.Status == 200) return null;
            if (result.Status == 401) { ObserveSessionStatus(result.Status); return "Your Warpgate session expired. Sign in again to continue."; }
            return result.Status == 404 ? "The request expired, was already handled, or is no longer available." : $"Warpgate returned HTTP {result.Status}. Check your session and try again.";
        }
        catch (Exception ex) { return "Could not submit the decision: " + ex.Message; }
    }

    private async Task<ApiResult> ApiAsync(string method, string path, object? body = null)
    {
        if (!OnOrigin(browser.Source?.ToString())) throw new InvalidOperationException("Sign in to Warpgate first.");
        var requestId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Add(requestId, tcs);
        // All dynamic data is JSON-encoded, not inserted into executable JavaScript.
        var payload = JsonSerializer.Serialize(new { requestId, method, path, body, expectedOrigin = origin!.GetLeftPart(UriPartial.Authority) });
        var script = $$"""
        (() => { const p = {{payload}}; (async () => {
          try {
            if (location.origin !== p.expectedOrigin) throw new Error('Origin changed');
            const options = { method: p.method, credentials: 'same-origin', redirect: 'error', cache: 'no-store', headers: { 'Accept': 'application/json' } };
            if (p.body !== null) { options.headers['Content-Type'] = 'application/json'; options.body = JSON.stringify(p.body); }
            const r = await fetch(p.path, options);
            const text = await r.text(); let data = null;
            try { data = text ? JSON.parse(text) : null; } catch { data = null; }
            window.chrome.webview.postMessage({ requestId: p.requestId, status: r.status, body: data });
          } catch (e) { window.chrome.webview.postMessage({ requestId: p.requestId, status: 0, error: String(e) }); }
        })(); })();
        """;
        try
        {
            await browser.CoreWebView2.ExecuteScriptAsync(script);
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally { pending.Remove(requestId); }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!OnOrigin(e.Source) || !OnOrigin(browser.Source?.ToString())) return;
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var root = json.RootElement;
            if (!root.TryGetProperty("requestId", out var id) || !pending.TryGetValue(id.GetString() ?? "", out var tcs)) return;
            var code = root.GetProperty("status").GetInt32();
            if (code == 0) { tcs.TrySetException(new InvalidOperationException("Network error or redirect while contacting Warpgate.")); return; }
            var body = root.TryGetProperty("body", out var value) ? value.Clone() : default;
            tcs.TrySetResult(new ApiResult(code, body));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException) { }
    }

    private void ObserveSessionStatus(int status)
    {
        if (sessionRecovery.Observe(status)) OpenSignInWindow();
        if (sessionRecovery.State == SessionState.Monitoring) signInWindow?.Close();
    }

    private void OpenSignInWindow()
    {
        if (!sessionRecovery.IsRequired) return;
        if (signInWindow is not null) { signInWindow.BringToFrontAndActivate(); return; }
        if (origin is null || environment is null)
        {
            status.Text = "Could not open sign-in. Reopen Warpgate and try again.";
            return;
        }

        var window = new SignInWindow(origin, environment, authenticatedWindow =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (!ReferenceEquals(signInWindow, authenticatedWindow) || !sessionRecovery.SignInAuthenticated()) return;
                status.Text = "Sign-in confirmed. Resuming approval monitoring.";
                authenticatedWindow.Close();
                _ = PollAsync();
            });
        }, message => status.Text = message);
        signInWindow = window;
        sessionRecovery.BeginSignIn();
        window.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(signInWindow, window)) signInWindow = null;
            var wasSigningIn = sessionRecovery.State == SessionState.SigningIn;
            sessionRecovery.SignInWindowClosed();
            if (wasSigningIn) status.Text = "Sign-in closed. Use the tray menu to try again.";
        };
        status.Text = "Signing in to Warpgate. Monitoring will resume automatically.";
        try { window.BringToFrontAndActivate(); }
        catch (Exception ex)
        {
            signInWindow = null;
            sessionRecovery.SignInWindowClosed();
            window.Dispose();
            status.Text = "Could not open sign-in window: " + ex.Message;
        }
    }
}

internal sealed record ApiResult(int Status, JsonElement Body);
internal enum SessionState { Monitoring, AuthenticationRequired, SigningIn, Unavailable }
internal static class SessionHealth
{
    internal static SessionState Classify(int status) => status switch
    {
        200 => SessionState.Monitoring,
        401 => SessionState.AuthenticationRequired,
        _ => SessionState.Unavailable
    };
}
internal sealed class SessionRecovery
{
    private bool signInPrompted;
    internal SessionState State { get; private set; } = SessionState.Unavailable;
    internal bool IsRequired => State is SessionState.AuthenticationRequired or SessionState.SigningIn;
    internal bool HasAuthenticatedSession { get; private set; }

    internal bool Observe(int status)
    {
        switch (SessionHealth.Classify(status))
        {
            case SessionState.Monitoring:
                State = SessionState.Monitoring;
                signInPrompted = false;
                HasAuthenticatedSession = true;
                return false;
            case SessionState.AuthenticationRequired:
                if (State != SessionState.SigningIn) State = SessionState.AuthenticationRequired;
                if (!HasAuthenticatedSession || signInPrompted) return false;
                signInPrompted = true;
                return true;
            default:
                if (State != SessionState.SigningIn) State = SessionState.Unavailable;
                return false;
        }
    }

    internal void BeginSignIn() { State = SessionState.SigningIn; signInPrompted = true; }
    internal bool SignInAuthenticated()
    {
        if (State != SessionState.SigningIn) return false;
        Observe(200);
        return true;
    }

    internal void SignInWindowClosed() { if (State == SessionState.SigningIn) State = SessionState.AuthenticationRequired; }
    internal void Reset() { State = SessionState.Unavailable; signInPrompted = false; HasAuthenticatedSession = false; }
}
internal sealed class SignInWindow : Form
{
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly Label status = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 8, 12, 8), Text = "Sign in to Warpgate. Monitoring resumes after sign-in." };
    private readonly System.Windows.Forms.Timer authenticationTimer = new() { Interval = 1000 };
    private readonly Uri signInUri;
    private readonly CoreWebView2Environment environment;
    private readonly Action<SignInWindow> authenticated;
    private bool authenticationConfirmed;

    internal SignInWindow(Uri origin, CoreWebView2Environment environment, Action<SignInWindow> authenticated, Action<string> reportPopupError)
    {
        this.environment = environment;
        this.authenticated = authenticated;
        signInUri = new Uri(origin, "/@warpgate/");
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Icon = Branding.Icon;
        Text = "Sign in to Warpgate";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Size = new Size(900, 740);
        MinimumSize = new Size(600, 450);
        MinimizeBox = false;
        MaximizeBox = false;
        TopMost = true;
        Controls.Add(browser);
        Controls.Add(status);
        Shown += async (_, _) => await NavigateAsync(reportPopupError);
        authenticationTimer.Tick += async (_, _) => await CheckAuthenticationAsync();
        FormClosed += (_, _) => { authenticationTimer.Stop(); authenticationTimer.Dispose(); browser.Dispose(); };
    }

    internal void BringToFrontAndActivate()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        BringToFront();
        Activate();
    }

    private async Task NavigateAsync(Action<string> reportPopupError)
    {
        try
        {
            await browser.EnsureCoreWebView2Async(environment);
            browser.CoreWebView2.Settings.IsNonClientRegionSupportEnabled = false;
            AttachPopupHandler(browser.CoreWebView2, environment, this, reportPopupError);
            browser.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            browser.CoreWebView2.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) status.Text = $"Sign-in page could not be loaded ({e.WebErrorStatus}). Check your connection and retry.";
                else _ = CheckAuthenticationAsync();
            };
            browser.CoreWebView2.Navigate(signInUri.ToString());
            authenticationTimer.Start();
        }
        catch (Exception ex) { status.Text = "Could not load Warpgate sign-in: " + ex.Message; }
    }

    private async Task CheckAuthenticationAsync()
    {
        if (authenticationConfirmed || browser.CoreWebView2 is null || !IsSignInOrigin(browser.Source?.ToString())) return;
        var expectedOrigin = JsonSerializer.Serialize(signInUri.GetLeftPart(UriPartial.Authority));
        await browser.CoreWebView2.ExecuteScriptAsync($$"""
        (() => {
          if (location.origin !== {{expectedOrigin}} || window.__warpgateSignInCheckPending) return;
          window.__warpgateSignInCheckPending = true;
          fetch('/@warpgate/api/auth/web-auth-requests', {
            credentials: 'same-origin', redirect: 'error', cache: 'no-store',
            headers: { 'Accept': 'application/json' }
          }).then(async response => {
            if (!response.ok) return;
            const requests = await response.json();
            if (Array.isArray(requests)) window.chrome.webview.postMessage('warpgate-session-authenticated');
          }).catch(() => {}).finally(() => { window.__warpgateSignInCheckPending = false; });
        })();
        """);
    }

    private bool IsSignInOrigin(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var actual) &&
        string.Equals(signInUri.Scheme, actual.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(signInUri.Host, actual.Host, StringComparison.OrdinalIgnoreCase) &&
        signInUri.Port == actual.Port;

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (authenticationConfirmed || !IsSignInOrigin(e.Source) ||
            e.WebMessageAsJson != "\"warpgate-session-authenticated\"") return;
        authenticationConfirmed = true;
        authenticationTimer.Stop();
        authenticated(this);
    }

    internal static void AttachPopupHandler(CoreWebView2 core, CoreWebView2Environment environment, Form owner, Action<string> reportError)
    {
        core.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            e.Handled = true;
            Form? popup = null;
            WebView2? view = null;
            try
            {
                var popupForm = new Form { Text = "Warpgate sign-in", Icon = Branding.Icon, Width = 700, Height = 800 };
                popup = popupForm;
                view = new WebView2 { Dock = DockStyle.Fill };
                popupForm.Controls.Add(view);
                await view.EnsureCoreWebView2Async(environment);
                AttachPopupHandler(view.CoreWebView2, environment, popupForm, reportError);
                e.NewWindow = view.CoreWebView2;
                var popupView = view;
                view.CoreWebView2.WindowCloseRequested += (_, _) => popupForm.Close();
                popupForm.FormClosed += (_, _) => popupView.Dispose();
                popupForm.Show(owner);
            }
            catch (Exception ex)
            {
                popup?.Dispose();
                view?.Dispose();
                reportError("Could not open sign-in window: " + ex.Message);
            }
            finally { deferral.Complete(); }
        };
    }
}
internal sealed record Approval(string Id, string Protocol, string? Address, DateTimeOffset Started, string Identification_String, string? State = null,
    [property: System.Text.Json.Serialization.JsonPropertyName("web_approval_caching_grace_seconds")] long? WebApprovalCachingGraceSeconds = null)
{
    public bool CanRemember => WebApprovalCachingGraceSeconds > 0;
}

internal enum Decision { Reject, Once, RememberTarget }
internal static class Decisions
{
    internal static object? Body(Decision decision) => decision switch {
        Decision.Once => new { scope = "Once" },
        Decision.RememberTarget => new { scope = "Target" },
        Decision.Reject => null,
        _ => throw new ArgumentOutOfRangeException(nameof(decision))
    };
    internal static string Duration(long seconds) {
        var (amount, unit) = seconds % 86400 == 0 ? (seconds / 86400, "day") :
            seconds % 3600 == 0 ? (seconds / 3600, "hour") :
            seconds % 60 == 0 ? (seconds / 60, "minute") : (seconds, "second");
        return $"{amount} {unit}" + (amount == 1 ? "" : "s");
    }
}

internal sealed class ApprovalDialog : Form
{
    private readonly RoundedButton approve = new() { Text = "Approve once", Width = 120, Height = 34 };
    private readonly RoundedButton reject = new() { Text = "Reject", Width = 100, Height = 34 };
    private readonly RoundedButton remember = new() { AutoSize = true, MinimumSize = new Size(0, 40), UseMnemonic = false };
    private readonly bool canRemember;
    private readonly Label info = new() { AutoSize = true, MaximumSize = new Size(450, 0) };
    private readonly Func<string, Decision, Task<string?>> decide;
    private readonly string id;
    private bool unavailable;
    private bool submitting;
    private readonly bool hasCode;

    public ApprovalDialog(Approval request, Func<string, Decision, Task<string?>> decide)
    {
        this.decide = decide; id = request.Id; canRemember = request.CanRemember; hasCode = !string.IsNullOrWhiteSpace(request.Identification_String);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Icon = Branding.Icon; Text = "Warpgate sign-in approval";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimizeBox = false; MaximizeBox = false; TopMost = true;
        var content = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(24), ColumnCount = 1, Width = 568 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 520));
        Label Line(string text, Font? font = null) => new() { AutoSize = true,
            MaximumSize = new Size(510, 0), Margin = new Padding(0, 0, 0, 12),
            Text = text, Font = font ?? Font, UseMnemonic = false };
        var heading = Line("Compare the code before approving", new Font(Font.FontFamily, 12, FontStyle.Bold));
        Control code;
        if (hasCode) {
            var tiles = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(510, 0), WrapContents = true, Anchor = AnchorStyles.None,
                Margin = new Padding(0, 10, 0, 24) };
            foreach (var character in request.Identification_String.EnumerateRunes())
                tiles.Controls.Add(new CodeTile(character.ToString()));
            code = tiles;
        } else code = Line("No code supplied");
        var instruction = Line("Only approve if this code matches the one shown by your connecting client.");
        var protocol = Line($"Protocol: {request.Protocol}");
        var source = Line($"Client address seen by Warpgate: {request.Address ?? "unknown"}");
        var time = Line($"Requested: {request.Started.LocalDateTime:g}");
        info.MaximumSize = new Size(510, 0); info.Margin = new Padding(0, 0, 0, 12); info.UseMnemonic = false;
        var buttons = new TableLayoutPanel { AutoSize = true, ColumnCount = 2,
            Width = 520, Margin = new Padding(0, 12, 0, 0), Padding = Padding.Empty };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        foreach (var button in new[] {reject, approve, remember}) {
            button.AutoSize = true; button.MinimumSize = new Size(0, 48);
            button.Padding = new Padding(16, 8, 16, 8); button.Dock = DockStyle.Fill;
            button.UseMnemonic = false;
        }
        reject.FillColor = Color.White; reject.BorderColor = Color.FromArgb(198, 155, 160);
        reject.ForeColor = Color.FromArgb(142, 41, 54);
        approve.FillColor = Color.FromArgb(238, 243, 251); approve.BorderColor = Color.FromArgb(160, 177, 205);
        approve.ForeColor = Color.FromArgb(37, 67, 110);
        reject.Margin = new Padding(0, 0, 8, 0); approve.Margin = new Padding(8, 0, 0, 0);
        buttons.Controls.Add(reject, 0, 0); buttons.Controls.Add(approve, 1, 0);
        foreach (var control in new Control[] { heading, code, instruction, protocol, source, time, info, buttons }) content.Controls.Add(control);
        if (canRemember) {
            remember.Text = $"Approve & remember for {Decisions.Duration(request.WebApprovalCachingGraceSeconds!.Value)}";
            remember.Margin = new Padding(0, 16, 0, 12);
            remember.FillColor = Color.FromArgb(49, 88, 145);
            remember.ForeColor = Color.White;
            remember.BorderColor = remember.FillColor;
            content.Controls.Add(remember);
            content.Controls.Add(Line("Remember applies to matching connections to this target during that window."));
        }
        Controls.Add(content);
        Shown += (_, _) => reject.Focus();
        approve.Enabled = !string.IsNullOrWhiteSpace(request.Identification_String);
        remember.Enabled = hasCode && canRemember;
        approve.Click += async (_, _) => await ActAsync(Decision.Once);
        reject.Click += async (_, _) => await ActAsync(Decision.Reject);
        remember.Click += async (_, _) => await ActAsync(Decision.RememberTarget);
    }
    private async Task ActAsync(Decision decision)
    {
        if (submitting || unavailable || (decision != Decision.Reject && !hasCode) ||
            (decision == Decision.RememberTarget && !canRemember)) return;
        submitting = true;
        approve.Enabled = reject.Enabled = remember.Enabled = false;
        var error = await decide(id, decision);
        if (IsDisposed) return;
        if (error is null) { Close(); return; }
        submitting = false;
        if (!unavailable) { info.Text = error; reject.Enabled = true; approve.Enabled = hasCode; remember.Enabled = hasCode && canRemember; }
    }
    public void MarkUnavailable() { unavailable = true; if (IsDisposed) return; approve.Enabled = reject.Enabled = remember.Enabled = false; info.Text = "This request is no longer pending."; }
}

internal sealed class CodeTile : Label
{
    internal CodeTile(string character) {
        Text = character; UseMnemonic = false; TextAlign = ContentAlignment.MiddleCenter;
        Font = new Font("Consolas", 26, FontStyle.Bold); ForeColor = Color.White;
        BackColor = Color.Transparent; Size = new Size(56, 68); Margin = new Padding(5);
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        base.OnPaintBackground(e);
        var r = ClientRectangle; r.Width--; r.Height--;
        var corner = Math.Max(2, (int)(12 * DeviceDpi / 96f));
        using var shape = new System.Drawing.Drawing2D.GraphicsPath();
        shape.AddArc(r.Left, r.Top, corner, corner, 180, 90);
        shape.AddArc(r.Right - corner, r.Top, corner, corner, 270, 90);
        shape.AddArc(r.Right - corner, r.Bottom - corner, corner, corner, 0, 90);
        shape.AddArc(r.Left, r.Bottom - corner, corner, corner, 90, 90);
        shape.CloseFigure();
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(Color.FromArgb(176, 49, 64));
        e.Graphics.FillPath(brush, shape);
    }
}

internal sealed class RoundedButton : Button
{
    internal Color FillColor = Color.White;
    internal Color BorderColor = Color.SlateGray;
    private bool hovered;
    private bool pressed;
    internal RoundedButton() {
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.Clear(Parent?.BackColor ?? SystemColors.Control);
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        if (r.Width <= 0 || r.Height <= 0) return;
        var diameter = Math.Min(Math.Min(r.Width, r.Height), Math.Max(4, (int)(18 * DeviceDpi / 96f)));
        using var shape = new System.Drawing.Drawing2D.GraphicsPath();
        shape.AddArc(r.Left, r.Top, diameter, diameter, 180, 90);
        shape.AddArc(r.Right - diameter, r.Top, diameter, diameter, 270, 90);
        shape.AddArc(r.Right - diameter, r.Bottom - diameter, diameter, diameter, 0, 90);
        shape.AddArc(r.Left, r.Bottom - diameter, diameter, diameter, 90, 90);
        shape.CloseFigure();
        var fill = !Enabled ? SystemColors.Control : pressed ? ControlPaint.Dark(FillColor, .12f) :
            hovered ? ControlPaint.Dark(FillColor, .04f) : FillColor;
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(fill);
        using var border = new Pen(Enabled ? BorderColor : SystemColors.ControlDark);
        e.Graphics.FillPath(brush, shape); e.Graphics.DrawPath(border, shape);
        TextRenderer.DrawText(e.Graphics, Text, Font, Rectangle.Inflate(r, -10, -4),
            Enabled ? ForeColor : SystemColors.GrayText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(r, -6, -6), ForeColor, fill);
    }
    protected override void OnMouseEnter(EventArgs e) { hovered = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { hovered = pressed = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) pressed = true; base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; base.OnMouseUp(e); Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) pressed = true; base.OnKeyDown(e); Invalidate(); }
    protected override void OnKeyUp(KeyEventArgs e) { pressed = false; base.OnKeyUp(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { pressed = false; base.OnLostFocus(e); Invalidate(); }
}
