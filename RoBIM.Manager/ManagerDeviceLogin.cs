using System.Diagnostics;
using RoBIM.Manager.Core;

namespace RoBIM.Manager;

public sealed partial class ManagerBackend
{
    private string? loginProgress;
    internal string? LoginProgress => loginProgress;

    private async Task LoginGitHub()
    {
        var device = new GitHubDeviceLogin();
        using var cancellation = new CancellationTokenSource();
        var code = await device.Begin(cancellation.Token);
        if (ModernDeviceLoginRequested is null)
            throw new IOException("GitHub 로그인 화면을 사용할 수 없습니다.");
        string? approvedToken = null;
        await ModernDeviceLoginRequested(code, cancellation, async () =>
        {
            Process.Start(new ProcessStartInfo(code.VerificationUri.AbsoluteUri) { UseShellExecute = true });
            var token = await device.Complete(code, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            approvedToken = token;
        });
        if (approvedToken is null) throw new IOException("GitHub 로그인이 취소되었습니다.");
        // The dialog cancels its own polling token when it closes.
        loginProgress = "GitHub 승인 완료 · 계정 정보를 확인하고 있습니다…";
        BackendChanged?.Invoke();
        await GitHubSession.UseDeviceToken(approvedToken);
        loginProgress = "GitHub 로그인 완료 · RoBIM 팀 권한을 확인하고 있습니다…";
        BackendChanged?.Invoke();
    }
}
