namespace RoBIM.Manager.Core;

internal sealed class LoginHttpError(HttpResponseMessage response) : IOException(
    response.StatusCode == System.Net.HttpStatusCode.TooManyRequests ||
    response.Headers.RetryAfter != null ||
    (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0"))
        ? "GitHub API 호출 한도에 도달했습니다. 잠시 후 다시 시도하세요."
        : (int)response.StatusCode == 403
            ? "GitHub 접근 거부(403) · 조직의 앱 접근 권한을 확인하세요."
            : $"GitHub 응답 오류 ({(int)response.StatusCode})")
{
    public int Status { get; } = (int)response.StatusCode;
    public bool Transient { get; } = response.Headers.RetryAfter == null && (int)response.StatusCode is 408 or 500 or 502 or 503 or 504;
}

internal static class LoginRecovery
{
    public static bool Transient(Exception error) => error is HttpRequestException or OperationCanceledException
        or LoginHttpError { Transient: true };

    public static string Reason(Exception error) => error switch
    {
        LoginHttpError http => http.Message,
        IOException { InnerException: OperationCanceledException or HttpRequestException } io => Reason(io.InnerException!),
        OperationCanceledException => "GitHub 응답 시간 초과",
        HttpRequestException => "GitHub 네트워크 연결 실패",
        _ => "GitHub 응답 확인 실패"
    };

    public static async Task<T> Run<T>(string stage, Func<Task<T>> operation, CancellationToken cancellation = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            try { return await operation(); }
            catch (Exception error) when (!cancellation.IsCancellationRequested)
            {
                Log(stage, error, attempt);
                if (!Transient(error) || attempt >= 2)
                {
                    if (error is OperationCanceledException or HttpRequestException)
                        throw new IOException(Reason(error) + " · 다시 시도하세요.", error);
                    throw;
                }
                await Task.Delay(800, cancellation);
            }
        }
    }

    // Never persist request URLs, exception messages, identities or device codes.
    public static void Log(string stage, Exception error, int attempt)
    {
        try
        {
            if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name != "RoBIM.Manager") return;
            var dir = ManagerPaths.CurrentUser().Data;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "login-diagnostics.log");
            if (File.Exists(path) && new FileInfo(path).Length > 131072) File.Move(path, path + ".old", true);
            var status = (error as LoginHttpError)?.Status;
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {stage} attempt={attempt} {error.GetType().Name} {status}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
