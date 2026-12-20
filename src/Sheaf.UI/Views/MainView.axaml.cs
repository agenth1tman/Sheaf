using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Sheaf.UI.Editor;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>How much room the app has: a phone, a tablet held upright, or a tablet on its side or a desktop.</summary>
public enum WidthClass { Compact, Medium, Expanded }

/// <summary>
/// The app's frame on every platform. It knows how wide it is (<see cref="WidthClass"/>) and says so to the screens
/// in it, as the style classes <c>compact</c>, <c>medium</c> and <c>expanded</c>, so they lay themselves out for a
/// phone, a tablet or a desktop; and which platform it is on, as <c>windows</c> or <c>android</c> on the window, so
/// controls can look as each platform's own do.
/// </summary>
public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        Sheet.Behind = Place;
        Home.SettingsRequested += (_, _) => Settings.Open();
        Home.Prompt = Prompt;
        Home.NewNotebookRequested += (_, folder) => NewNotebook.Open(folder);
        Home.NewImageRequested += (_, _) => NewImage.Open();
        Home.NewPdfRequested += async (_, paper) => await OpenBlankAsync(editor => editor.OpenBlankPdfAsync(paper.Width, paper.Height));
        NewImage.Made += async (_, size) => await OpenBlankAsync(editor => editor.OpenImageAsync(null, size));
        Home.OpenRequested += async (_, path) => await OpenAsync(path);
        Welcome.Started += (_, _) => NewNotebook.Open();
        NewNotebook.Made += async (_, path) =>
        {
            Home.Reload();
            await OpenAsync(path);
        };
        // A notebook made, renamed or removed anywhere shows here at once.
        NotebookLibrary.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Home.Reload);
    }

    public WidthClass Room { get; private set; } = WidthClass.Expanded;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top is not null)
        {
            top.BackRequested += GoBack;
            // On the window, so menus and popups (which open outside this view) follow the platform too.
            top.Classes.Set("android", OperatingSystem.IsAndroid());
            top.Classes.Set("windows", !OperatingSystem.IsAndroid());
        }
        bool windowed = top is Window;
        Classes.Set("windowed", windowed);
        Home.Windowed = windowed;
        FollowMotionSetting();
        Avalonia.Threading.Dispatcher.UIThread.Post(MakeSpare, Avalonia.Threading.DispatcherPriority.ApplicationIdle);
        // The first time, with nothing in the library yet, a word of welcome.
        if (Home.IsEmpty && !App.Settings.Welcomed)
        {
            App.Settings.Welcomed = true;
            App.SaveSettings();
            Avalonia.Threading.Dispatcher.UIThread.Post(Welcome.Open, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>With reduced motion, the "reduced" class turns off the styles' transitions everywhere in the app.</summary>
    public void FollowMotionSetting()
    {
        Classes.Set("reduced", Motion.Reduced);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } top) top.BackRequested -= GoBack;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Android's Back (an Escape nothing else took): closes the top-most thing open (a question, a sheet, the find bar),
    /// then the document. Only on Home does Back leave the app, as it does in other apps.
    /// </summary>
    async void GoBack(object? sender, RoutedEventArgs e)
    {
        if (Prompt.IsOpen) Prompt.Cancel();
        else if (Equation.IsOpen) Equation.Cancel();
        else if (Signing.IsOpen) Signing.Cancel();
        else if (NewImage.IsOpen) NewImage.Close();
        else if (Welcome.IsOpen) Welcome.Close();
        else if (Settings.IsOpen) Settings.Close();
        else if (NewNotebook.IsOpen) NewNotebook.Close();
        else if (_editor is { } editor)
        {
            e.Handled = true;
            if (!editor.PutAwayOne()) await editor.CloseAsync();
            return;
        }
        else if (!Home.PutAwayOne()) return;
        e.Handled = true;
    }

    /// <summary>The class for a width in device-independent pixels: under 600 a phone, under 840 a tablet upright.</summary>
    public static WidthClass ClassOf(double width) => width < 600 ? WidthClass.Compact : width < 840 ? WidthClass.Medium : WidthClass.Expanded;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        WidthClass now = ClassOf(e.NewSize.Width);
        if (now == Room && Classes.Contains(ClassName(now))) return;
        Room = now;
        foreach (WidthClass each in Enum.GetValues<WidthClass>()) Classes.Set(ClassName(each), each == now);
        Home.Fit(now);
        NewNotebook.Fit(now);
        NewImage.Fit(now);
        Equation.Fit(now);
        Signing.Fit(now);
        Settings.Fit(now);
        Welcome.Fit(now);
        Prompt.Fit(now);
        _editor?.Fit(now);
        _spare?.Fit(now);
    }

    EditorView? _editor, _spare;

    /// <summary>
    /// Makes an editor ahead and lays it out unseen behind Home, while Home has nothing to do: making and first laying
    /// out an editor takes a good part of a second, which would otherwise come between the tap and the cover moving.
    /// </summary>
    void MakeSpare()
    {
        if (_spare is not null || _editor is not null) return;
        _spare = new EditorView { Opacity = 0, IsHitTestVisible = false, Focusable = false };
        _spare.Fit(Room);
        Place.Children.Add(_spare);
        WarmSoon();
    }

    bool _warmed;

    /// <summary>A second after starting, once the app has nothing to do, the first-time costs are paid unseen.</summary>
    void WarmSoon()
    {
        if (_warmed) return;
        Avalonia.Threading.DispatcherTimer.RunOnce(
            () => Avalonia.Threading.Dispatcher.UIThread.Post(WarmPopups, Avalonia.Threading.DispatcherPriority.ApplicationIdle), TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Opens a menu unseen and closes it again while the app sits idle after starting: the first menu or popover of a
    /// session held the screen's thread about 150 ms (Avalonia making its popup layer and a menu's templates for the
    /// first time), at the first right-click, More or symbol popover. After this, the first costs what any other does.
    /// A document opened with the app (Open With, a file dropped on it) never shows Home idle, so the editor does it
    /// then; whatever had the keyboard has it back afterwards. Then the editor pays its own first costs (see
    /// <see cref="EditorView.Warm"/>).
    /// </summary>
    void WarmPopups()
    {
        Control? over = _editor is { } open ? open : Home.IsVisible ? Home : null;
        if (_warmed || over is null || over.Bounds.Width <= 0) return;
        TopLevel? top = TopLevel.GetTopLevel(this);
        Avalonia.Input.IInputElement? focused = top?.FocusManager?.GetFocusedElement();
        // Someone typing already (Home's search, a text box placed at once): the menu would take the keys. Later.
        if (focused is TextBox)
        {
            Avalonia.Threading.DispatcherTimer.RunOnce(() => Avalonia.Threading.Dispatcher.UIThread.Post(WarmPopups, Avalonia.Threading.DispatcherPriority.ApplicationIdle), TimeSpan.FromSeconds(5));
            return;
        }
        _warmed = true;
        var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.TopEdgeAlignedLeft };
        menu.FlyoutPresenterClasses.Add("unseen");
        menu.Items.Add(new MenuItem { Header = "Sheaf" });
        menu.Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(menu.Hide, Avalonia.Threading.DispatcherPriority.Background);
        menu.Closed += (_, _) =>
        {
            if (focused is Avalonia.Input.InputElement { IsEffectivelyVisible: true } element) element.Focus();
            // The editor in use (or the one made ahead) next, at the next idle moment.
            Avalonia.Threading.DispatcherTimer.RunOnce(() => Avalonia.Threading.Dispatcher.UIThread.Post(
                () => (_editor ?? _spare)?.Warm(), Avalonia.Threading.DispatcherPriority.ApplicationIdle), TimeSpan.FromMilliseconds(300));
        };
        menu.ShowAt(over);
    }

    /// <summary>The document open now, if any.</summary>
    public EditorView? Editor => _editor;

    /// <summary>
    /// Opens a notebook or a PDF in place of Home (one at a time for now); Back brings Home again. A notebook opened
    /// from its cover grows out of it into the editor, and goes back into it when closed.
    /// </summary>
    public async Task OpenAsync(string path)
    {
        if (_editor is not null)
        {
            if (string.Equals(_editor.FilePath, path, StringComparison.OrdinalIgnoreCase)) return;
            await _editor.CloseAsync();
        }
        (Rect Bounds, int Cover)? from = Home.IsVisible ? Home.OpenedFrom : null;
        // The editor made while Home was idle, when there is one: making the first one takes a quarter of a second.
        EditorView editor = _spare ?? new EditorView();
        _spare = null;
        editor.Fit(Room);
        editor.Prompt = Prompt;
        editor.Equation = Equation;
        editor.SignatureAsk = Signing;
        editor.Closed += (_, _) => ShowHome(editor);
        _editor = editor;
        // One still flying back into its cover goes at once.
        foreach (EditorView closing in Place.Children.OfType<EditorView>().Where(other => other != editor).ToList()) Place.Children.Remove(closing);
        if (editor.Parent is null) Place.Children.Add(editor);
        editor.Focusable = true;
        editor.Opacity = 1;
        editor.IsHitTestVisible = true;
        Classes.Set("editing", true);
        WarmSoon();
        // The window's buttons float over the page in a pill of their own: frosted as the editor's pills are.
        if (Classes.Contains("windowed")) editor.FrostBehind(WindowPill);
        if (from is { } cover && !Motion.Reduced && Home.TranslatePoint(cover.Bounds.Position, Place) is { } at)
        {
            // The cover grows at once while the document is read; the editor fades in over it once the document is
            // there, its pages in view are drawn (made on a worker, so the flight doesn't stall), and the cover has
            // come at least half way. If that takes longer, the board waits, filling the window in the desk's colour;
            // after a second the editor comes anyway.
            editor.Opacity = 0;
            editor.IsHitTestVisible = false;
            bool loaded = false;
            double flown = 0;
            EventHandler? pagesMade = null;
            var opened = System.Diagnostics.Stopwatch.StartNew();
            var fade = new SpringMotion(editor, MotionTokens.Snappy, shown =>
            {
                editor.Opacity = shown;
                if (shown < 0.999) return;
                Flight.Hide();
                editor.IsHitTestVisible = true;
                editor.PagesMade -= pagesMade;
            });
            void Reveal()
            {
                if (loaded && flown >= 0.5 && _editor == editor && (editor.PagesReady || opened.ElapsedMilliseconds > 1000)) fade.Target = 1;
            }
            pagesMade = (_, _) => Reveal();
            editor.PagesMade += pagesMade;
            Avalonia.Threading.DispatcherTimer.RunOnce(Reveal, TimeSpan.FromMilliseconds(1050));
            Flight.Fly(new Rect(at, cover.Bounds.Size), new Rect(Place.Bounds.Size), cover.Cover, opening: true,
                open =>
                {
                    flown = open;
                    Home.Opacity = 1 - Math.Clamp((open - 0.2) * 2, 0, 1);
                    Reveal();
                },
                () =>
                {
                    Home.IsVisible = false;
                    Home.Opacity = 1;
                    if (editor.Opacity >= 0.999) Flight.Hide();
                    Reveal();
                },
                hold: true);
            await editor.OpenAsync(path);
            loaded = true;
            // Laid out and drawn once first, so the pages in view have started being made.
            Avalonia.Threading.Dispatcher.UIThread.Post(Reveal, Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        Home.IsVisible = false;
        await editor.OpenAsync(path);
    }

    /// <summary>Starts a blank document in place of Home: an image, or a new PDF.</summary>
    async Task OpenBlankAsync(Func<EditorView, Task> start)
    {
        if (_editor is not null) await _editor.CloseAsync();
        if (_editor is not null) return;
        EditorView editor = _spare ?? new EditorView();
        _spare = null;
        editor.Fit(Room);
        editor.Prompt = Prompt;
        editor.Equation = Equation;
        editor.SignatureAsk = Signing;
        editor.Closed += (_, _) => ShowHome(editor);
        _editor = editor;
        if (editor.Parent is null) Place.Children.Add(editor);
        editor.Focusable = true;
        editor.Opacity = 1;
        editor.IsHitTestVisible = true;
        Classes.Set("editing", true);
        if (Classes.Contains("windowed")) editor.FrostBehind(WindowPill);
        Home.IsVisible = false;
        WarmSoon();
        await start(editor);
    }

    /// <summary>The document closed: Home comes back, and a notebook goes back into its cover on the shelf.</summary>
    void ShowHome(EditorView editor)
    {
        Classes.Set("editing", false);
        if (_editor == editor) _editor = null;
        Home.IsVisible = true;
        Home.Reload();
        Avalonia.Threading.Dispatcher.UIThread.Post(MakeSpare, Avalonia.Threading.DispatcherPriority.ApplicationIdle);
        string path = editor.FilePath ?? "";
        if (Motion.Reduced)
        {
            Place.Children.Remove(editor);
            return;
        }
        // Once Home is laid out again, find where the notebook's cover stands and fly back into it.
        Home.Opacity = 0;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (Home.CoverOf(path) is { } cover && Home.TranslatePoint(cover.Bounds.Position, Place) is { } at)
                Flight.Fly(new Rect(at, cover.Bounds.Size), new Rect(Place.Bounds.Size), cover.Cover, opening: false,
                    open =>
                    {
                        editor.Opacity = Math.Clamp((open - 0.55) / 0.35, 0, 1);
                        Home.Opacity = 1 - Math.Clamp((open - 0.1) / 0.5, 0, 1);
                    },
                    () =>
                    {
                        Place.Children.Remove(editor);
                        Home.Opacity = 1;
                    });
            else
            {
                Place.Children.Remove(editor);
                Home.Opacity = 1;
            }
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Saves the open document before the app closes or goes into the background.</summary>
    public Task SaveNowAsync() => _editor?.SaveNowAsync() ?? Task.CompletedTask;

    static string ClassName(WidthClass width) => width.ToString().ToLowerInvariant();
}
