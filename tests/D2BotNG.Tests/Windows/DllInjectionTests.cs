using System.Diagnostics;
using D2BotNG.Engine.Handoff;
using D2BotNG.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Windows;

/// <summary>
/// Injection must report what LoadLibrary actually did. It used to ignore both the wait and the
/// thread's result and report success regardless, so a DLL that failed to load launched a game
/// with no bot in it, which then sat there until the heartbeat watchdog killed it.
/// </summary>
public sealed class DllInjectionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "d2botng-inject-" + Guid.NewGuid().ToString("N"));
    private readonly ProcessManager _processManager;
    private readonly Process _target;

    public DllInjectionTests()
    {
        Directory.CreateDirectory(_directory);
        _processManager = new ProcessManager(
            NullLogger<ProcessManager>.Instance,
            new DaclOverwriter(NullLogger<DaclOverwriter>.Instance),
            new HandoffContext());

        // A windowless process that idles until killed: it waits on a stdin nobody writes to.
        _target = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true
        })!;
    }

    [Fact]
    public async Task AFileThatIsNotALibraryFailsTheInjection()
    {
        var notALibrary = Path.Combine(_directory, "not-a-library.dll");
        await File.WriteAllTextAsync(notALibrary, "this is not a PE image");

        Assert.False(await _processManager.InjectDllAsync(_target, notALibrary));
    }

    [Fact]
    public async Task ALibraryThatLoadsSucceeds()
    {
        var library = Path.Combine(Environment.SystemDirectory, "version.dll");

        Assert.True(await _processManager.InjectDllAsync(_target, library));
    }

    [Fact]
    public async Task ASlowLoadIsWaitedOutAndReported()
    {
        using var done = new ManualResetEvent(false);
        var slow = 0;

        var wait = ProcessManager.WaitForLoadAsync(done.SafeWaitHandle.DangerousGetHandle(),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(10), () => Interlocked.Increment(ref slow));
        await Task.Delay(500);
        done.Set();

        Assert.True(await wait);
        Assert.Equal(1, slow);
    }

    [Fact]
    public async Task ALoadThatNeverReturnsTimesOut()
    {
        using var never = new ManualResetEvent(false);

        Assert.False(await ProcessManager.WaitForLoadAsync(never.SafeWaitHandle.DangerousGetHandle(),
            TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(300), () => { }));
    }

    [Fact]
    public void AZeroExitCodeIsCheckedAgainstTheModuleList()
    {
        // The low half of a 64-bit HMODULE can be zero for a module that did load.
        Assert.True(ProcessManager.LoadLibrarySucceeded(0, () => true));
        Assert.False(ProcessManager.LoadLibrarySucceeded(0, () => false));
        Assert.True(ProcessManager.LoadLibrarySucceeded(0x10000000, () => throw new InvalidOperationException()));
    }

    public void Dispose()
    {
        try
        {
            _target.Kill();
            _target.WaitForExit(5000);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }

        _target.Dispose();
        _processManager.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}
