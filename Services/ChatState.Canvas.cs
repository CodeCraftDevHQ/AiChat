namespace AiChat.Services;

/// <summary>Canvas: a big panel to read and edit a code block, preview it and ask the model for changes.</summary>
public partial class ChatState
{
    public bool CanvasOpen { get; private set; }
    public string CanvasLang { get; private set; } = "";
    public string CanvasText { get; set; } = "";

    public void OpenCanvas(string lang, string text)
    {
        CanvasLang = lang ?? "";
        CanvasText = text ?? "";
        CanvasOpen = true;
        Notify();
    }

    public void CloseCanvas()
    {
        CanvasOpen = false;
        CanvasText = "";
        Notify();
    }

    /// <summary>Sends the edited text to the model with the user's change request, in the current chat.</summary>
    public async Task CanvasAskAsync(string instruction)
    {
        if (IsStreaming || string.IsNullOrWhiteSpace(instruction)) return;
        var msg = CanvasHelper.AskMessage(instruction, CanvasLang, CanvasText);
        CloseCanvas();
        await SendAsync(msg);
    }

    public Task CanvasSaveAsync() => SaveTextAsync("canvas." + CanvasHelper.Ext(CanvasLang), CanvasText);
}
