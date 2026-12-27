using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace DriveExtractor.UiTests;

// A client of the real WinUI automation peers. No mouse, keyboard or screen coordinates.
internal sealed class AppSession : IDisposable
{
    private readonly Process process;
    private readonly AutomationElement window;
    private readonly TimeSpan timeout = TimeSpan.FromSeconds(25);

    public AppSession(string id, string? executable, params string[] inputs)
    {
        string exe = executable ?? Path.ChangeExtension(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "app-path.txt")).Trim(), ".exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("Build the app before testing.", exe);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.Environment["DRIVEEXTRACTOR_UI_TEST_ID"] = id;
        foreach (var input in inputs) start.ArgumentList.Add(input);
        process = Process.Start(start) ?? throw new Exception("App did not launch.");
        AutomationElement? element = null;
        try
        {
            Wait("the test process's main window", () =>
            {
                process.Refresh();
                // The provider can briefly refuse connections while the window is being created.
                return process.MainWindowHandle != IntPtr.Zero && (element = AutomationElement.FromHandle(process.MainWindowHandle)) != null;
            });
            window = element!;
            if (window.Current.ProcessId != process.Id) throw new Exception("Unexpected window owner.");
        }
        catch { Dispose(); throw; }
    }

    private AutomationElement? Find(string id) => window.FindFirst(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    public void Wait(string description, Func<bool> test)
    {
        var clock = Stopwatch.StartNew();
        Exception? last = null;
        while (clock.Elapsed < timeout)
        {
            if (process.HasExited) throw new Exception($"App exited with {process.ExitCode} while waiting for {description}.");
            try { if (test()) return; }
            catch (Exception e) when (e is ElementNotAvailableException or COMException) { last = e; }
            Thread.Sleep(100);
        }
        throw new TimeoutException($"Timed out waiting for {description}.", last);
    }

    public AutomationElement Get(string id)
    {
        AutomationElement? result = null;
        Wait(id, () => (result = Find(id)) != null);
        return result!;
    }

    public void Gone(string id) => Wait($"removal of {id}", () => Find(id) == null);
    public void Text(string id, string expected) =>
        Wait($"{id} containing '{expected}'", () => Find(id)?.Current.Name.Contains(expected, StringComparison.Ordinal) == true);

    public void Ready() => Wait("enabled navigation", () => Find("ExtractTab")?.Current.IsEnabled == true);

    public AutomationElement Named(string name)
    {
        AutomationElement? result = null;
        var condition = new PropertyCondition(AutomationElement.NameProperty, name);
        Wait($"'{name}'", () => (result = window.FindFirst(TreeScope.Descendants, condition)) != null);
        return result!;
    }

    public void Missing(string name) => Wait($"no '{name}'", () => window.FindFirst(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.NameProperty, name)) == null);

    // Ends the process without any shutdown code, like a crash or power loss.
    public void Kill()
    {
        process.Kill();
        process.WaitForExit();
    }

    public void InvokeNamed(string name) => ((InvokePattern)Named(name).GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    public void Dialog(string title, string response = "CloseButton", bool anotherDialog = false)
    {
        Named(title);
        Invoke(response);
        if (anotherDialog) return;
        Gone("CloseButton");
        Ready();
    }

    public void Invoke(string id)
    {
        var element = Get(id);
        if (!element.Current.IsEnabled) throw new Exception($"{id} is disabled.");
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) ((InvokePattern)invoke).Invoke();
        else if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var item)) ((SelectionItemPattern)item).Select();
        else if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var menu)) ((ExpandCollapsePattern)menu).Expand();
        else throw new Exception($"Cannot invoke {id}.");
    }

    // Windows closes an open menu when another suite's window takes the focus.
    public void Menu(string menu, string item)
    {
        Wait($"{item} in {menu}", () =>
        {
            if (Find(item) is not { } choice)
            {
                ((ExpandCollapsePattern)Get(menu).GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                return false;
            }
            ((InvokePattern)choice.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            return true;
        });
    }

    // The same retry as Menu, for a choice in a ComboBox.
    public void Choose(string combo, string item)
    {
        Wait($"{item} in {combo}", () =>
        {
            var box = Get(combo);
            var choice = box.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                new PropertyCondition(AutomationElement.NameProperty, item)));
            if (choice == null)
            {
                ((ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                return false;
            }
            ((SelectionItemPattern)choice.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            var menu = (ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern);
            if (menu.Current.ExpandCollapseState != ExpandCollapseState.Collapsed) menu.Collapse();
            return true;
        });
    }

    public void Toggle(string id) => ((TogglePattern)Get(id).GetCurrentPattern(TogglePattern.Pattern)).Toggle();

    public void State(string id, ToggleState state) => Wait($"{id} set to {state}", () =>
        Find(id)?.GetCurrentPattern(TogglePattern.Pattern) is TogglePattern toggle && toggle.Current.ToggleState == state);

    // Scrolls a page to its end and checks that the title above it didn't move.
    public void Pinned(string title, string page)
    {
        // Wait for a page that is still sliding in.
        Wait($"a scrollable {page}", () => Find(page)?.GetCurrentPattern(ScrollPattern.Pattern) is ScrollPattern pattern && pattern.Current.VerticallyScrollable);
        var before = Get(title).Current.BoundingRectangle;
        var scroll = (ScrollPattern)Get(page).GetCurrentPattern(ScrollPattern.Pattern);
        scroll.SetScrollPercent(ScrollPattern.NoScroll, 100);
        Wait($"the end of {page}", () => scroll.Current.VerticalScrollPercent > 99);
        var after = Get(title).Current;
        if (after.IsOffscreen || after.BoundingRectangle != before) throw new Exception($"{title} moved while scrolling {page}.");
        scroll.SetScrollPercent(ScrollPattern.NoScroll, 0);
    }

    public void Enter(string id, string text) => ((ValuePattern)Get(id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(text);

    public void Dump()
    {
        if (process.HasExited) return;
        try
        {
            foreach (AutomationElement element in window.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                var info = element.Current;
                var text = info.Name.ReplaceLineEndings(" ");
                Console.Error.WriteLine($"  {info.ControlType.ProgrammaticName} {info.AutomationId} {text[..Math.Min(text.Length, 120)]}");
            }
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
    }

    public void Dispose()
    {
        if (!process.HasExited)
        {
            process.CloseMainWindow();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                process.WaitForExit();
            }
        }
        process.Dispose();
    }
}
