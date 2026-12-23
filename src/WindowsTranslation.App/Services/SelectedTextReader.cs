using System.Windows.Automation;
using System.Windows.Automation.Text;
using WindowsTranslation.App.Interop;

namespace WindowsTranslation.App.Services;

internal static class SelectedTextReader
{
    public static async Task<string> ReadAsync(nint target, int limit, CancellationToken ct)
    {
        // Cross-process UI Automation can block on a busy application. Keep it off the WPF thread.
        var text = await Task.Run(() => ReadSelection(target, limit, ct), ct)
            .WaitAsync(TimeSpan.FromSeconds(3), ct);
        ct.ThrowIfCancellationRequested();
        if (Win32Interop.GetForegroundWindow() != target)
            throw new InvalidOperationException("当前窗口已切换，请重新划词。");
        return text;
    }

    private static string ReadSelection(nint target, int limit, CancellationToken ct)
    {
        var focus = AutomationElement.FocusedElement;
        if (focus == null || focus.Current.ProcessId == Environment.ProcessId)
            throw new InvalidOperationException("请在其他应用中选中文字，再按划词快捷键。");

        // Some editors expose the selection on the enclosing document rather than the focused child.
        TextPattern? pattern = null;
        var element = focus;
        for (int depth = 0; element != null && depth < 48; depth++)
        {
            ct.ThrowIfCancellationRequested();
            if (element.Current.IsPassword)
                throw new UnauthorizedAccessException("为保护隐私，不读取密码框中的文字。");
            if (pattern == null && element.TryGetCurrentPattern(TextPattern.Pattern, out var candidate))
                pattern = (TextPattern)candidate;
            if (element.Current.NativeWindowHandle == target) break;
            element = TreeWalker.RawViewWalker.GetParent(element);
        }

        if (element == null || element.Current.NativeWindowHandle != target || pattern == null
            || pattern.SupportedTextSelection == SupportedTextSelection.None)
            throw new InvalidOperationException("这个应用未提供可读取的选区，请改用框选翻译。");

        ct.ThrowIfCancellationRequested();
        var ranges = pattern.GetSelection();
        if (ranges.Length > 1)
            throw new InvalidOperationException("请选择一段连续的文字。");
        if (ranges.Length == 0 || ranges[0].CompareEndpoints(TextPatternRangeEndpoint.Start, ranges[0], TextPatternRangeEndpoint.End) == 0)
            throw new InvalidOperationException("请先用鼠标选中文字，再按划词快捷键。");

        ct.ThrowIfCancellationRequested();
        if (Win32Interop.GetForegroundWindow() != target)
            throw new InvalidOperationException("当前窗口已切换，请重新划词。");
        var text = ranges[0].GetText(limit + 1);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("所选内容没有可翻译的文字。");
        if (text.Length > limit)
            throw new InvalidOperationException($"选中文字过长，请分段选择，每次最多 {limit} 个字符。");
        if (!focus.Equals(AutomationElement.FocusedElement))
            throw new InvalidOperationException("输入焦点已改变，请重新划词。");
        return text.Trim();
    }
}
