using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;

namespace iPhoneWifiTransfer;

public partial class MainWindow : Window
{
    private WebApplication? _server;
    private IFileProvider? _webRoot;
    private string _token = "";
    private string _address = "";
    private readonly string _receiveFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iPhoneWiFiReceived");

    public MainWindow()
    {
        InitializeComponent();
        IpInputBox.Text = GetInitialIp();
        Loaded += async (_, _) => await StartServerAsync();
        Closed += async (_, _) =>
        {
            if (_server is not null)
            {
                await _server.StopAsync();
                await _server.DisposeAsync();
            }
        };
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
            case 1: // Fixed: keep the generated code between launches.
            {
                var settingsFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "iPhoneWifiTransfer");
                var tokenFile = Path.Combine(settingsFolder, "token.txt");
                Directory.CreateDirectory(settingsFolder);

                var saved = File.Exists(tokenFile) ? File.ReadAllText(tokenFile).Trim() : "";
                if (!IsValidToken(saved))
                {
                    saved = NewShortToken();
                    File.WriteAllText(tokenFile, saved);
                }
                return saved;
            }
            case 2: // Manual
            {
                var entered = TokenInputBox.Text.Trim();
                if (!IsValidToken(entered))
                    throw new InvalidOperationException("手动短码需为 4–16 位英文字母或数字，不能包含空格或符号。");
                return entered;
            }
            default: // Automatic: generate a new short code each time the server starts.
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

    private static string GetSettingsFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "iPhoneWifiTransfer");

    private static string GetInitialIp()
    {
        var ipFile = Path.Combine(GetSettingsFolder(), "ip.txt");
        if (File.Exists(ipFile))
        {
            var saved = File.ReadAllText(ipFile).Trim();
            if (IPAddress.TryParse(saved, out var parsed)
                && parsed.AddressFamily == AddressFamily.InterNetwork)
                return saved;
        }

        return GetLanAddress() ?? "";
    }

    private string ResolveIpAddress()
    {
        var entered = IpInputBox.Text.Trim();
        if (!IPAddress.TryParse(entered, out var parsed)
            || parsed.AddressFamily != AddressFamily.InterNetwork)
            throw new InvalidOperationException("请输入有效的 IPv4 地址，例如 192.168.0.101。");

        Directory.CreateDirectory(GetSettingsFolder());
        File.WriteAllText(Path.Combine(GetSettingsFolder(), "ip.txt"), entered);
        return parsed.ToString();
    }

    private async Task StartServerAsync()
    {
        try
        {
            var ip = ResolveIpAddress();
            _token = ResolveToken();

            if (_server is not null)
            {
                await _server.StopAsync();
                await _server.DisposeAsync();
                _server = null;
            }

            Directory.CreateDirectory(_receiveFolder);

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseKestrel().UseUrls("http://0.0.0.0:8765");
            var app = builder.Build();

            // Static web assets are embedded in the assembly for single-file publishing.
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

            await app.StartAsync();
            _server = app;

            _address = $"http://{ip}:8765/?token={_token}";

            AddressBox.Text = _address;
            LogBox.Text = $"服务已启动，端口 8765。\r\n连接短码：{_token}\r\n接收目录：{_receiveFolder}\r\n\r\n请在 iPhone Safari 打开上方地址。\r\n如果 Windows 防火墙弹出提示，请允许专用网络访问。";
        }
        catch (Exception ex)
        {
            AddressBox.Text = "启动失败";
            LogBox.Text = ex.ToString();
            MessageBox.Show(ex.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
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
