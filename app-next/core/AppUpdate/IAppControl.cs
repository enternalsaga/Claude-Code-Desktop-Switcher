namespace Switcher.Core;

/// <summary>Stopping and starting Claude, behind one door so tests use doubles. The host gives the real one.</summary>
public interface IAppControl
{
    /// <summary>"graceful", "forced" or "failed" (see <see cref="GracefulQuit"/>).</summary>
    Task<string> StopAsync(int pid, string expectedName, CancellationToken ct = default);

    /// <summary>Starts the profile that has this folder.</summary>
    Task LaunchAsync(string profilePath, CancellationToken ct = default);
}
