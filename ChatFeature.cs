using System.Windows;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace iPhoneWifiTransfer;

public partial class MainWindow
{
    private DispatcherTimer? _chatTimer;
    private long _lastChatId;

    private void StartChatPolling()
    {
        _chatTimer?.Stop();
        _chatTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _chatTimer.Tick += (_, _) =>
        {
            foreach (var item in ChatStore.GetAfter(_lastChatId))
            {
                _lastChatId = Math.Max(_lastChatId, item.Id);
                ChatMessagesBox.AppendText($"[{item.Time:HH:mm:ss}] {item.Sender}：{item.Text}{Environment.NewLine}{Environment.NewLine}");
            }
            ChatMessagesBox.ScrollToEnd();
            ChatStatusText.Text = "消息通道已连接 · 与手机实时同步";
        };
        _chatTimer.Start();
    }

    private void ChatSend_Click(object sender, RoutedEventArgs e)
    {
        var message = ChatInputBox.Text.Trim();
        if (message.Length == 0) return;
        if (message.Length > 1000) { ChatStatusText.Text = "消息不能超过 1000 个字符。"; return; }
        var sent = ChatStore.Add("电脑", message);
        _lastChatId = Math.Max(_lastChatId, sent.Id);
        ChatMessagesBox.AppendText($"[{sent.Time:HH:mm:ss}] {sent.Sender}：{sent.Text}{Environment.NewLine}{Environment.NewLine}");
        ChatMessagesBox.ScrollToEnd();
        ChatInputBox.Clear();
    }

    private void MapChatApi(WebApplication app)
    {
        app.MapGet("/api/messages", (HttpRequest request) =>
        {
            if (request.Query["token"] != _token) return Results.Unauthorized();
            long.TryParse(request.Query["after"], out var after);
            return Results.Json(ChatStore.GetAfter(after));
        });
        app.MapPost("/api/messages", async (HttpRequest request) =>
        {
            if (request.Query["token"] != _token) return Results.Unauthorized();
            var payload = await request.ReadFromJsonAsync<ChatSendRequest>();
            var message = payload?.Text?.Trim();
            if (string.IsNullOrWhiteSpace(message)) return Results.BadRequest(new { error = "消息不能为空" });
            if (message.Length > 1000) return Results.BadRequest(new { error = "消息不能超过 1000 个字符" });
            return Results.Json(ChatStore.Add("iPhone", message));
        });
    }
}

internal sealed record ChatMessage(long Id, string Sender, string Text, DateTime Time);
internal sealed record ChatSendRequest(string? Text);
internal static class ChatStore
{
    private static readonly object Gate = new();
    private static readonly List<ChatMessage> Messages = new();
    private static long _nextId;
    public static ChatMessage Add(string sender, string text)
    {
        lock (Gate)
        {
            var item = new ChatMessage(++_nextId, sender, text, DateTime.Now);
            Messages.Add(item);
            if (Messages.Count > 300) Messages.RemoveRange(0, Messages.Count - 300);
            return item;
        }
    }
    public static ChatMessage[] GetAfter(long id)
    {
        lock (Gate) return Messages.Where(x => x.Id > id).ToArray();
    }
}