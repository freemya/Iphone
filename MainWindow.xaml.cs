using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Win32;

namespace iPhoneWifiTransfer;

public partial class MainWindow : Window
{
    private const int ServerPort = 8765;
    private readonly string _settingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
    private readonly AppSettings _settings;
    private WebApplication? _server;
    private IFileProvider? _webRoot;
    private string _token = "";
    private string _address = "";
    private string _receiveFolder;
    private bool _isFinalClose;

    private sealed class AppSettings
    {
        public string IpAddress { get; set; } = "";
        public int TokenMode { get; set; }
        public string ManualToken { get; set; } = "";
        public string FixedToken { get; set; } = "";
        public string ReceiveFolder { get; set; } = "";
    }

    public MainWindow()
    {
        InitializeComponent();
        _settings = LoadSettings();
        _receiveFolder = string.IsNullOrWhiteSpace(_settings.ReceiveFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iPhoneWiFiReceived")
            : _settings.ReceiveFolder;

        IpInputBox.Text = !string.IsNullOrWhiteSpace(_settings.IpAddress)
            ? _settings.IpAddress
            : GetLanAddress() ?? "";
        TokenModeBox.SelectedIndex = Math.Clamp(_settings.TokenMode, 0, 2);
        TokenInputBox.Text = _settings.ManualToken;
        UpdateFolderDisplay();

        Loaded += async (_, _) => await StartServerAsync();
        Closing += async (_, e) =>
        {
            if (_isFinalClose) return;
            e.Cancel = true;
            IsEnabled = false;

            try
            {
                _chatTimer?.Stop();
                if (_server is not null)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    try { await _server.StopAsync(timeout.Token); } catch { }
                    try { await _server.DisposeAsync(); } catch { }
                    _server = null;
                }
            }
            finally
            {
                // The elevated guardian detects this process exit and removes the firewall rule.
                _isFinalClose = true;
                Close();
            }
        };
    }

    private AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath)) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"读取设置文件失败，将使用默认设置。\n{ex.Message}", "设置读取失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Migrate settings from older versions into the EXE directory on next save.
        var oldFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iPhoneWifiTransfer");
        var oldIpFile = Path.Combine(oldFolder, "ip.txt");
        var oldTokenFile = Path.Combine(oldFolder, "token.txt");
        return new AppSettings
        {
            IpAddress = File.Exists(oldIpFile) ? File.ReadAllText(oldIpFile).Trim() : "",
            FixedToken = File.Exists(oldTokenFile) ? File.ReadAllText(oldTokenFile).Trim() : ""
        };
    }

    private void SaveSettings()
    {
        _settings.IpAddress = IpInputBox.Text.Trim();
        _settings.TokenMode = TokenModeBox.SelectedIndex;
        _settings.ManualToken = TokenInputBox.Text.Trim();
        _settings.ReceiveFolder = _receiveFolder;
        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string NewShortToken()
    {
        const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        return new string(Enumerable.Range(0, 8)
            .Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)])
            .ToArray());
    }

    private static bool IsValidToken(string value) =>
        value.Length is >= 4 and <= 16 && value.All(char.IsLetterOrDigit);

    private string ResolveToken()
    {
        switch (TokenModeBox.SelectedIndex)
        {
            case 1:
                if (!IsValidToken(_settings.FixedToken))
                    _settings.FixedToken = NewShortToken();
                return _settings.FixedToken;
            case 2:
            {
                var entered = TokenInputBox.Text.Trim();
                if (!IsValidToken(entered))
                    throw new InvalidOperationException("手动短码需为 4–16 位英文字母或数字，不能包含空格或符号。");
                return entered;
            }
            default:
                return NewShortToken();
        }
    }

    private static string? GetLanAddress()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up
                && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .SelectMany(ni => ni.GetIPProperties().UnicastAddresses
                .Where(ua => ua.Address.AddressFamily == AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(ua.Address))
                .Select(ua => new
                {
                    Address = ua.Address,
                    HasGateway = ni.GetIPProperties().GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetwork
                        && !g.Address.Equals(IPAddress.Any))
                }))
            .OrderByDescending(x => x.HasGateway)
            .ToList();

        return candidates.FirstOrDefault()?.Address.ToString();
    }

    private string ResolveIpAddress()
    {
        var entered = IpInputBox.Text.Trim();
        if (!IPAddress.TryParse(entered, out var parsed)
            || parsed.AddressFamily != AddressFamily.InterNetwork)
            throw new InvalidOperationException("请输入有效的 IPv4 地址，例如 192.168.0.101。");
        return parsed.ToString();
    }

    private void UpdateFolderDisplay()
    {
        FolderPathBox.Text = _receiveFolder;
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 iPhone 接收文件的保存目录",
            InitialDirectory = Directory.Exists(_receiveFolder) ? _receiveFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;

        _receiveFolder = dialog.FolderName;
        Directory.CreateDirectory(_receiveFolder);
        SaveSettings();
        UpdateFolderDisplay();
        LogBox.Text = $"文件保存目录已更改为：\r\n{_receiveFolder}\r\n后续接收的文件将保存到此处。";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_receiveFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_receiveFolder}\"") { UseShellExecute = true });
    }

    private async Task StartServerAsync()
    {
        try
        {
            var ip = ResolveIpAddress();
            _token = ResolveToken();
            Directory.CreateDirectory(_receiveFolder);
            SaveSettings();

            // Only the small guardian process is elevated; the file-transfer UI and server stay unelevated.
            if (!await App.EnsureFirewallGuardianAsync())
                throw new InvalidOperationException("未完成管理员授权，防火墙规则未能建立，服务没有启动。请重新启动程序并在 Windows 权限提示中选择“是”。");

            if (_server is not null)
            {
                await _server.StopAsync();
                await _server.DisposeAsync();
                _server = null;
            }

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseKestrel().UseUrls($"http://0.0.0.0:{ServerPort}");
            var app = builder.Build();

            _webRoot = new ManifestEmbeddedFileProvider(typeof(App).Assembly, "wwwroot");
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = _webRoot });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = _webRoot });

            app.MapPost("/upload", async (HttpRequest request) =>
            {
                if (request.Query["token"] != _token) return Results.Unauthorized();
                if (!request.HasFormContentType) return Results.BadRequest("Expected multipart form.");
                var form = await request.ReadFormAsync();
                if (form.Files.Count == 0) return Results.BadRequest("No file selected.");

                foreach (var file in form.Files)
                {
                    var safeName = Path.GetFileName(file.FileName);
                    if (string.IsNullOrWhiteSpace(safeName)) safeName = "upload.bin";
                    var destination = Path.Combine(_receiveFolder, $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}_{safeName}");
                    await using var output = File.Create(destination);
                    await file.CopyToAsync(output);
                }

                return Results.Ok(new { message = $"已接收 {form.Files.Count} 个文件" });
            });

            app.MapGet("/files", (HttpRequest request) =>
            {
                if (request.Query["token"] != _token) return Results.Unauthorized();
                return Results.Json(Directory.GetFiles(_receiveFolder)
                    .Select(p => new { name = Path.GetFileName(p), size = new FileInfo(p).Length }).ToArray());
            });

            app.MapGet("/download/{name}", (HttpRequest request, string name) =>
            {
                if (request.Query["token"] != _token) return Results.Unauthorized();
                var safeName = Path.GetFileName(name);
                var path = Path.Combine(_receiveFolder, safeName);
                return File.Exists(path)
                    ? Results.File(path, "application/octet-stream", safeName)
                    : Results.NotFound();
            });

            MapChatApi(app);

            await app.StartAsync();
            _server = app;
            StartChatPolling();

            _address = $"http://{ip}:{ServerPort}/?token={_token}";
            AddressBox.Text = _address;
            LogBox.Text = $"服务已启动，端口 {ServerPort}。\r\n连接短码：{_token}\r\n接收目录：{_receiveFolder}\r\n\r\n主程序以普通权限运行；独立防火墙助手会在本程序退出或崩溃后自动清理规则。\r\n请在 iPhone Safari 打开上方地址。";
        }
        catch (Exception ex)
        {
            AddressBox.Text = "启动失败";
            LogBox.Text = ex.ToString();
            MessageBox.Show(ex.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RefreshIpAndAddress_Click(object sender, RoutedEventArgs e)
    {
        var ip = GetLanAddress();
        if (string.IsNullOrWhiteSpace(ip))
        {
            IpInputBox.Text = "";
            AddressBox.Text = "获取不到本机局域网 IP";
            _address = "";
            LogBox.Text = "获取不到本机局域网 IPv4 地址。请确认电脑已连接 Wi-Fi 或以太网，然后重试；也可以手动输入 IPv4 地址。";
            MessageBox.Show("获取不到本机局域网 IP 地址。请检查网络连接，或在 IP 输入框中手动填写 IPv4 地址。",
                "获取 IP 失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IpInputBox.Text = ip;
        LogBox.Text = $"已获取本机局域网 IP：{ip}\r\n正在重新启动服务并生成访问地址……";
        await StartServerAsync();
    }

    private void TokenModeBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (TokenInputBox is not null)
        {
            TokenInputBox.IsEnabled = TokenModeBox.SelectedIndex == 2;
            TokenInputBox.Visibility = TokenModeBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void CopyAddress_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_address)) Clipboard.SetText(_address);
    }

    private async void Restart_Click(object sender, RoutedEventArgs e) => await StartServerAsync();
}
