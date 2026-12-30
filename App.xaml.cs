using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace iPhoneWifiTransfer;

public partial class App : Application
{
    private const string FirewallRuleName = "iPhone WiFi Transfer TCP 8765";
    private const string LegacyFirewallRuleName = "iPhone WiFi Transfer";
    private const int ServerPort = 8765;
    private static Mutex? _singleInstanceMutex;
    private static bool _ownsMutex;
    private static Task<bool>? _firewallGuardianTask;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The elevated helper runs in a separate process and never creates the main window.
        if (e.Args.Length >= 3 && e.Args[0] == "--firewall-guardian")
        {
            if (int.TryParse(e.Args[1], out var parentPid))
                await RunFirewallGuardianAsync(parentPid, e.Args[2]);
            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\iPhoneWifiTransfer_SingleInstance", out _ownsMutex);
        if (!_ownsMutex)
        {
            MessageBox.Show("iPhone Wi-Fi 文件传输已经在运行。请使用已打开的窗口，避免重复占用服务端口。",
                "程序已运行", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    public static Task<bool> EnsureFirewallGuardianAsync()
    {
        _firewallGuardianTask ??= StartFirewallGuardianAsync();
        return _firewallGuardianTask;
    }

    private static async Task<bool> StartFirewallGuardianAsync()
    {
        var parentPid = Environment.ProcessId;
        var marker = Path.Combine(Path.GetTempPath(), $"iPhoneWifiTransfer-{parentPid}.ready");
        try
        {
            if (File.Exists(marker)) File.Delete(marker);

            var startInfo = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName
                    ?? throw new InvalidOperationException("无法定位程序文件。"),
                Arguments = $"--firewall-guardian {parentPid} \"{marker}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(startInfo);

            for (var i = 0; i < 300; i++)
            {
                if (File.Exists(marker))
                {
                    var result = await File.ReadAllTextAsync(marker);
                    File.Delete(marker);
                    return result == "OK";
                }
                await Task.Delay(100);
            }

            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The user cancelled the UAC consent prompt.
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(marker)) File.Delete(marker); } catch { }
        }
    }

    private static async Task RunFirewallGuardianAsync(int parentPid, string marker)
    {
        var addCode = -1;
        try
        {
            await RunNetshAsync($"advfirewall firewall delete rule name=\"{FirewallRuleName}\"");
            addCode = await RunNetshAsync(
                $"advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow protocol=TCP localport={ServerPort} remoteip=localsubnet profile=private");
            await File.WriteAllTextAsync(marker, addCode == 0 ? "OK" : $"ERROR:{addCode}");
            if (addCode != 0) return;

            try
            {
                using var parent = Process.GetProcessById(parentPid);
                await parent.WaitForExitAsync();
            }
            catch (ArgumentException)
            {
                // The main process exited before the guardian finished starting.
            }
            catch (InvalidOperationException)
            {
                // The parent process is already gone.
            }
        }
        catch
        {
            try { await File.WriteAllTextAsync(marker, $"ERROR:{addCode}"); } catch { }
        }
        finally
        {
            // This elevated process owns the rule and removes it even if the main app crashes.
            try { await RunNetshAsync($"advfirewall firewall delete rule name=\"{FirewallRuleName}\""); } catch { }
        }
    }

    private static async Task RemoveOwnedFirewallRulesAsync()
    {
        await RunNetshAsync($"advfirewall firewall delete rule name=\\"{FirewallRuleName}\\"");
        // Also remove the rule name used by the earlier manual/legacy setup.
        await RunNetshAsync($"advfirewall firewall delete rule name=\\"{LegacyFirewallRuleName}\\"");
    }

    private static async Task<int> RunNetshAsync(string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        process.Start();
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
}
