using System.Diagnostics;
using System.Runtime.InteropServices;
using W = System.Windows;
using WC = System.Windows.Controls;
using WM = System.Windows.Media;
using WI = System.Windows.Input;

namespace Cadabra.App;

/// <summary>
/// The windows, in WPF with its Fluent theme (Windows 11's look, following its light or dark mode). Built
/// in code; the few styles WPF has no Fluent version of (the switch) are small XAML strings.
/// </summary>
internal static class Ui
{
    static W.Application? app;

    /// <summary>The WPF application object, for the Fluent theme; WPF windows run on WinForms' message loop.</summary>
    public static void Start()
    {
        if (app != null) return;
        app = new W.Application { ShutdownMode = W.ShutdownMode.OnExplicitShutdown };
#pragma warning disable WPF0001
        app.ThemeMode = Look.Override is { } dark ? (dark ? W.ThemeMode.Dark : W.ThemeMode.Light) : W.ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources["Switch"] = W.Markup.XamlReader.Parse(SwitchStyle);
        app.Resources["NavItem"] = W.Markup.XamlReader.Parse(NavItemStyle);
        ApplyAccent(Look.Dark);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Look.Override == null) app.Dispatcher.BeginInvoke(() => ApplyAccent(Look.Dark));
        };
    }

    /// <summary>For snapshots: light or dark.</summary>
    public static void SetDark(bool dark)
    {
#pragma warning disable WPF0001
        if (app != null) app.ThemeMode = dark ? W.ThemeMode.Dark : W.ThemeMode.Light;
#pragma warning restore WPF0001
        ApplyAccent(dark);
    }

    /// <summary>Cadabra's accent (docs/visual-language.md) instead of the system's, for switches, buttons and selection.</summary>
    static void ApplyAccent(bool dark)
    {
        if (app == null) return;
        WM.Color C(Color c, byte a = 255) => WM.Color.FromArgb(a, c.R, c.G, c.B);
        var accent = dark ? Look.AccentDark : Look.Accent;
        var onAccent = dark ? Look.Ink : Color.White;
        void Brush(string key, WM.Color color) { var b = new WM.SolidColorBrush(color); b.Freeze(); app.Resources[key] = b; }
        Brush("AccentFillColorDefaultBrush", C(accent));
        Brush("AccentFillColorSecondaryBrush", C(accent, 0xE6));
        Brush("AccentFillColorTertiaryBrush", C(accent, 0xCC));
        Brush("AccentTextFillColorPrimaryBrush", C(accent));
        Brush("AccentTextFillColorSecondaryBrush", C(accent));
        Brush("TextOnAccentFillColorPrimaryBrush", C(onAccent));
        Brush("AccentControlElevationBorderBrush", C(accent));
        // The accent's ramp (the brand Accent in the middle), for whatever Fluent derives from it.
        var ramp = new (string Key, int Rgb)[]
        {
            ("SystemAccentColorDark3", 0x2E2470), ("SystemAccentColorDark2", 0x3F33A8), ("SystemAccentColorDark1", 0x5546DC),
            ("SystemAccentColor", 0x6A5CF5), ("SystemAccentColorLight1", 0x8577FF), ("SystemAccentColorLight2", 0x9B8CFF), ("SystemAccentColorLight3", 0xBDB2FF),
        };
        foreach (var (key, rgb) in ramp) app.Resources[key] = WM.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        // Accent buttons have colors of their own.
        Brush("AccentButtonBackground", C(accent));
        Brush("AccentButtonBackgroundPointerOver", C(accent, 0xE6));
        Brush("AccentButtonBackgroundPressed", C(accent, 0xCC));
        Brush("AccentButtonForeground", C(onAccent));
        Brush("AccentButtonForegroundPointerOver", C(onAccent));
        Brush("AccentButtonForegroundPressed", C(onAccent, 0xCC));
        Brush("AccentButtonBorderBrush", C(accent));
        Brush("AccentButtonBorderBrushPointerOver", C(accent));
        Brush("AccentButtonBorderBrushPressed", C(accent));
    }

    /// <summary>Makes <paramref name="window"/> a Cadabra window: icon, keyboard from the WinForms loop, rounded corners.</summary>
    public static void Prepare(W.Window window)
    {
        using (var mark = Look.Mark(64)) window.Icon = Look.ToWpf(mark);
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(window);
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new W.Interop.WindowInteropHelper(window).Handle;
            int round = 2;   // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        };
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // MARK: Building blocks

    public static void Themed(W.FrameworkElement element, W.DependencyProperty property, string key) => element.SetResourceReference(property, key);

    public static WC.TextBlock Text(string text, double size = 14, bool strong = false, bool secondary = false, bool wrap = true)
    {
        var block = new WC.TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? W.TextWrapping.Wrap : W.TextWrapping.NoWrap };
        if (strong) block.FontWeight = W.FontWeights.SemiBold;
        Themed(block, WC.TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        if (!wrap) block.TextTrimming = W.TextTrimming.CharacterEllipsis;
        return block;
    }

    /// <summary>A glyph from Windows' icon font.</summary>
    public static WC.TextBlock Glyph(string glyph, double size = 16)
    {
        var block = new WC.TextBlock { Text = glyph, FontSize = size, FontFamily = new WM.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), VerticalAlignment = W.VerticalAlignment.Center };
        Themed(block, WC.TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return block;
    }

    public static WC.Image Mark(double size)
    {
        using var bitmap = Look.Mark((int)Math.Ceiling(size * 2));
        return new WC.Image { Source = Look.ToWpf(bitmap), Width = size, Height = size };
    }

    /// <summary>A section heading above cards.</summary>
    public static WC.TextBlock Heading(string text)
    {
        var block = Text(text, 14, strong: true);
        block.Margin = new W.Thickness(2, 18, 0, 6);
        return block;
    }

    /// <summary>A rounded card holding rows, like Windows Settings.</summary>
    public static WC.Border Card(params W.UIElement[] rows)
    {
        var stack = new WC.StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0)
            {
                var line = new WC.Border { Height = 1, Margin = new W.Thickness(-16, 0, -16, 0) };
                Themed(line, WC.Border.BackgroundProperty, "CardStrokeColorDefaultBrush");
                stack.Children.Add(line);
            }
            stack.Children.Add(rows[i]);
        }
        var card = new WC.Border { CornerRadius = new W.CornerRadius(8), BorderThickness = new W.Thickness(1), Padding = new W.Thickness(16, 4, 16, 4), Margin = new W.Thickness(0, 0, 0, 4), Child = stack };
        Themed(card, WC.Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        Themed(card, WC.Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    /// <summary>A setting: its title and description on the left, its control on the right.</summary>
    public static WC.Grid Row(string title, string? detail, W.UIElement? control, string? glyph = null)
    {
        var grid = new WC.Grid { Margin = new W.Thickness(0, 10, 0, 10), MinHeight = 36 };
        grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(1, W.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });
        if (glyph != null)
        {
            var icon = Glyph(glyph, 18);
            icon.Margin = new W.Thickness(0, 0, 14, 0);
            grid.Children.Add(icon);
        }
        var words = new WC.StackPanel { VerticalAlignment = W.VerticalAlignment.Center, Margin = new W.Thickness(0, 0, 16, 0) };
        words.Children.Add(Text(title, 14));
        if (!string.IsNullOrEmpty(detail)) words.Children.Add(Text(detail, 12, secondary: true));
        WC.Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (control is W.FrameworkElement element)
        {
            element.VerticalAlignment = W.VerticalAlignment.Center;
            WC.Grid.SetColumn(element, 2);
            grid.Children.Add(element);
        }
        return grid;
    }

    /// <summary>An on/off switch.</summary>
    public static WC.Primitives.ToggleButton Switch(bool value, Action<bool> set)
    {
        var toggle = new WC.Primitives.ToggleButton { IsChecked = value, Width = 40, Height = 20 };
        toggle.SetResourceReference(W.FrameworkElement.StyleProperty, "Switch");
        toggle.Checked += (_, _) => set(true);
        toggle.Unchecked += (_, _) => set(false);
        return toggle;
    }

    public static WC.ComboBox Choice<T>(IReadOnlyList<T> values, Func<T, string> title, T current, Action<T> set, double width = 240)
    {
        var box = new WC.ComboBox { MinWidth = width };
        foreach (var value in values) box.Items.Add(title(value));
        box.SelectedIndex = Math.Max(0, values.ToList().IndexOf(current));
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0 && box.IsLoaded) set(values[box.SelectedIndex]); };
        return box;
    }

    public static WC.Button Button(string text, Action click, bool accent = false)
    {
        var button = new WC.Button { Content = text, Padding = new W.Thickness(14, 5, 14, 6), MinWidth = 96 };
        if (accent) button.SetResourceReference(W.FrameworkElement.StyleProperty, "AccentButtonStyle");
        button.Click += (_, _) => click();
        return button;
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) { Cadabra.Log.Write($"couldn't open {target}: {e.Message}"); }
    }

    /// <summary>A navigation item like Windows Settings': a soft fill when selected or under the pointer, and an accent pill.</summary>
    const string NavItemStyle = """
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ListBoxItem">
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ListBoxItem">
                <Grid Margin="0,2" Background="Transparent">
                  <Border x:Name="Fill" CornerRadius="5" Background="Transparent"/>
                  <Border x:Name="Pill" Width="3" Height="16" CornerRadius="1.5" HorizontalAlignment="Left"
                          Background="{DynamicResource AccentFillColorDefaultBrush}" Visibility="Collapsed"/>
                  <ContentPresenter Margin="10,7,8,7"/>
                </Grid>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Fill" Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}"/>
                  </Trigger>
                  <Trigger Property="IsSelected" Value="True">
                    <Setter TargetName="Fill" Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}"/>
                    <Setter TargetName="Pill" Property="Visibility" Value="Visible"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """;

    /// <summary>Takes <paramref name="element"/> out of the panel it is in, so a page built again can hold it.</summary>
    public static T Detach<T>(T element) where T : W.FrameworkElement
    {
        if (element.Parent is WC.Panel panel) panel.Children.Remove(element);
        else if (element.Parent is WC.ContentControl content) content.Content = null;
        else if (element.Parent is WC.Decorator decorator) decorator.Child = null;
        return element;
    }

    /// <summary>A switch drawn like Windows 11's: a pill with a knob, the accent color when on.</summary>
    const string SwitchStyle = """
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Focusable" Value="True"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ToggleButton">
                <Grid Background="Transparent" Width="40" Height="20">
                  <Border x:Name="Track" CornerRadius="10" BorderThickness="1"
                          BorderBrush="{DynamicResource ControlStrongStrokeColorDefaultBrush}"
                          Background="{DynamicResource ControlAltFillColorSecondaryBrush}"/>
                  <Ellipse x:Name="Knob" Width="12" Height="12" HorizontalAlignment="Left" Margin="4,0,0,0"
                           Fill="{DynamicResource TextFillColorSecondaryBrush}"/>
                </Grid>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsChecked" Value="True">
                    <Setter TargetName="Track" Property="Background" Value="{DynamicResource AccentFillColorDefaultBrush}"/>
                    <Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource AccentFillColorDefaultBrush}"/>
                    <Setter TargetName="Knob" Property="Fill" Value="{DynamicResource TextOnAccentFillColorPrimaryBrush}"/>
                    <Setter TargetName="Knob" Property="Margin" Value="24,0,0,0"/>
                  </Trigger>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Knob" Property="Width" Value="14"/>
                    <Setter TargetName="Knob" Property="Height" Value="14"/>
                  </Trigger>
                  <Trigger Property="IsEnabled" Value="False">
                    <Setter Property="Opacity" Value="0.45"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """;
}

/// <summary>Settings: changes apply at once and are saved as they are made. Laid out like Windows Settings.</summary>
internal sealed class SettingsWindow : W.Window
{
    readonly AppController app;
    Preferences Prefs => app.Prefs;
    readonly WC.ContentControl page = new();
    readonly WC.TextBlock status = Ui.Text("", 12, secondary: true);
    readonly WC.TextBlock correctionStatus = Ui.Text("", 13, secondary: true);
    readonly WC.ProgressBar progress = new() { Height = 4, Minimum = 0, Maximum = 1, Visibility = W.Visibility.Collapsed, Margin = new W.Thickness(0, 6, 0, 0) };
    readonly WC.Button download;
    readonly WC.TextBlock updateStatus = Ui.Text("", 12, secondary: true);
    readonly WC.Button updateButton = Ui.Button("", () =>
    {
        if (Updater.Shared.Status == Updater.State.Ready) Tray.Current?.InstallUpdate();
        else Tray.Current?.CheckForUpdates();
    });
    readonly WC.ListView learned = new() { MinHeight = 160, MaxHeight = 260 };
    readonly List<(string Title, string Glyph, Func<W.UIElement> Build)> sections;
    readonly WC.ListBox nav = new() { BorderThickness = new W.Thickness(0), Background = WM.Brushes.Transparent };

    public SettingsWindow(AppController app)
    {
        this.app = app;
        nav.SetResourceReference(WC.ItemsControl.ItemContainerStyleProperty, "NavItem");
        Ui.Prepare(this);
        Title = S.T("Cadabra 设置", "Cadabra Settings");
        Width = 920; Height = 680; MinWidth = 720; MinHeight = 480;
        WindowStartupLocation = W.WindowStartupLocation.CenterScreen;
        download = Ui.Button("", () =>
        {
            if (Corrector.Shared.Status == Corrector.State.Downloading) Corrector.Shared.CancelDownload();
            else Corrector.Shared.StartDownload(Prefs.CorrectionModel);
        }, accent: true);

        sections =
        [
            (S.T("通用", "General"), "", General),
            (S.T("纠错", "Correction"), "", Correction),
            (S.T("词汇", "Vocabulary"), "", Vocabulary),
            (S.T("关于", "About"), "", About),
        ];

        var root = new WC.Grid();
        root.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(250) });
        root.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(1, W.GridUnitType.Star) });

        // The left side: the mark, the state, the sections.
        var side = new WC.DockPanel { Margin = new W.Thickness(12, 14, 8, 12) };
        var header = new WC.StackPanel { Orientation = WC.Orientation.Horizontal, Margin = new W.Thickness(8, 0, 0, 16) };
        header.Children.Add(Ui.Mark(36));
        var name = new WC.StackPanel { Margin = new W.Thickness(12, 0, 0, 0), VerticalAlignment = W.VerticalAlignment.Center, MaxWidth = 170 };
        name.Children.Add(Ui.Text("Cadabra", 16, strong: true));
        name.Children.Add(status);
        header.Children.Add(name);
        WC.DockPanel.SetDock(header, WC.Dock.Top);
        side.Children.Add(header);
        foreach (var (title, glyph, _) in sections)
        {
            var item = new WC.StackPanel { Orientation = WC.Orientation.Horizontal };
            item.Children.Add(Ui.Glyph(glyph, 16));
            var label = Ui.Text(title, 14, wrap: false);
            label.Margin = new W.Thickness(14, 0, 0, 0);
            item.Children.Add(label);
            nav.Items.Add(new WC.ListBoxItem { Content = item });
        }
        var historyLink = new WC.StackPanel { Orientation = WC.Orientation.Horizontal };
        historyLink.Children.Add(Ui.Glyph("", 16));
        var historyLabel = Ui.Text(S.T("历史记录…", "History…"), 14, wrap: false);
        historyLabel.Margin = new W.Thickness(14, 0, 0, 0);
        historyLink.Children.Add(historyLabel);
        nav.Items.Add(new WC.ListBoxItem { Content = historyLink });
        nav.SelectionChanged += (_, _) =>
        {
            if (nav.SelectedIndex == sections.Count) { Tray.Current?.ShowHistory(); nav.SelectedIndex = shown; return; }
            if (nav.SelectedIndex >= 0) Show(nav.SelectedIndex);
        };
        side.Children.Add(nav);
        root.Children.Add(side);

        var scroll = new WC.ScrollViewer { VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto, Content = page, Padding = new W.Thickness(28, 18, 32, 28) };
        WC.Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);
        Content = root;

        nav.SelectedIndex = 0;
        UpdateFrom(app);
        app.Learned.Changed += OnLearnedChanged;
        Closed += (_, _) => app.Learned.Changed -= OnLearnedChanged;
    }

    int shown;

    /// <summary>Shows the section at <paramref name="index"/> (for snapshots too).</summary>
    public void Show(int index)
    {
        shown = index;
        if (nav.SelectedIndex != index) { nav.SelectedIndex = index; return; }   // its SelectionChanged comes back here
        var content = new WC.StackPanel { MaxWidth = 820 };
        var title = Ui.Text(sections[index].Title, 28, strong: true);
        title.Margin = new W.Thickness(0, 0, 0, 8);
        content.Children.Add(title);
        content.Children.Add(sections[index].Build());
        page.Content = content;
        UpdateFrom(app);
    }

    public int SectionCount => sections.Count;

    void OnLearnedChanged() => Dispatcher.BeginInvoke(FillLearned);

    void Changed() => app.PrefsChanged();

    W.UIElement General()
    {
        var panel = new WC.StackPanel();
        var triggerDetail = Ui.Text(Prefs.Trigger.Detail(Prefs.Hotkey), 12, secondary: true);
        WC.ComboBox? editBox = null;
        int[] editKeys = [-1, .. Enum.GetValues<Hotkey>().Select(k => (int)k)];
        var hotkey = Ui.Choice(Enum.GetValues<Hotkey>(), k => k.Title(), Prefs.Hotkey, k =>
        {
            Prefs.Hotkey = k;
            triggerDetail.Text = Prefs.Trigger.Detail(k);
            if (Prefs.EditHotkey == k) { Prefs.EditHotkey = null; if (editBox != null) editBox.SelectedIndex = 0; }   // one key can't do both
            Changed();
        });
        var trigger = Ui.Choice(Enum.GetValues<TriggerMode>(), m => m.Title(), Prefs.Trigger, m => { Prefs.Trigger = m; triggerDetail.Text = m.Detail(Prefs.Hotkey); Changed(); });
        editBox = Ui.Choice(editKeys, i => i < 0 ? S.T("关闭", "Off") : ((Hotkey)i).Title(), Prefs.RewriteKey is { } e ? (int)e : -1, i =>
        {
            if (i >= 0 && (Hotkey)i == Prefs.Hotkey) { Prefs.EditHotkey = null; editBox!.SelectedIndex = 0; }
            else Prefs.EditHotkey = i < 0 ? null : (Hotkey)i;
            Changed();
        });
        var keys = Ui.Card(
            Ui.Row(S.T("听写键", "Dictation key"), S.T("单独按的键，按住说话。录音时按 Esc 取消。", "A key pressed on its own: hold it and talk. Esc cancels a recording."), hotkey, ""),
            Ui.Row(S.T("用法", "How it starts"), null, trigger, ""),
            Ui.Row(S.T("改写键", "Rewrite key"), S.T("选中文字，按住它说要怎么改（「翻译成英文」「写正式一点」）；没选中时就在光标处写。要用纠错模型。", "Select text, hold it and say how to change it (“translate to English”, “make it formal”); with nothing selected it writes at the cursor. Uses the correction model."), editBox, ""));
        triggerDetail.Margin = new W.Thickness(32, 0, 0, 10);
        ((WC.StackPanel)keys.Child).Children.Insert(3, triggerDetail);
        panel.Children.Add(keys);

        panel.Children.Add(Ui.Heading(S.T("识别", "Recognition")));
        var mics = new List<string> { "" };
        mics.AddRange(AudioRecorder.Devices());
        if (Prefs.Microphone.Length > 0 && !mics.Contains(Prefs.Microphone)) mics.Add(Prefs.Microphone);
        panel.Children.Add(Ui.Card(
            Ui.Row(S.T("语言", "Language"), null, Ui.Choice(Enum.GetValues<Language>(), l => l.Title(), Prefs.Language, l => { Prefs.Language = l; Changed(); app.LoadModel(); }, 280), ""),
            Ui.Row(S.T("麦克风", "Microphone"), null, Ui.Choice(mics, m => m.Length == 0 ? S.T("系统默认麦克风", "System default microphone") : m, Prefs.Microphone, m => { Prefs.Microphone = m; Changed(); }, 280), "")));

        panel.Children.Add(Ui.Heading(S.T("输入", "Typing")));
        panel.Children.Add(Ui.Card(
            Ui.Row(S.T("说话时显示文字", "Show the words while you talk"), S.T("直接打进输入框，说完换成最终结果；或者只显示在录音条里。", "Typed into the field and replaced by the final text, or shown in the recording bar only."),
                   Ui.Choice(Enum.GetValues<LivePreview>(), m => m.Title(), Prefs.LivePreview, m => { Prefs.LivePreview = m; Changed(); }), ""),
            Ui.Row(S.T("自动打到光标处", "Type at the cursor"), S.T("关掉的话只复制到剪贴板。", "Off: copy to the clipboard only."), Ui.Switch(Prefs.AutoPaste, v => { Prefs.AutoPaste = v; Changed(); }), ""),
            Ui.Row(S.T("粘贴后恢复原来的剪贴板", "Put the clipboard back after pasting"), null, Ui.Switch(Prefs.RestoreClipboard, v => { Prefs.RestoreClipboard = v; Changed(); }), ""),
            Ui.Row(S.T("去掉句末的句号", "Drop the period at the end"), null, Ui.Switch(Prefs.DropTrailingPeriod, v => { Prefs.DropTrailingPeriod = v; Changed(); }), ""),
            Ui.Row(S.T("提示音", "Sounds"), null, Ui.Switch(Prefs.Sounds, v => { Prefs.Sounds = v; Changed(); }), "")));

        panel.Children.Add(Ui.Heading(S.T("其他", "Other")));
        panel.Children.Add(Ui.Card(
            Ui.Row(S.T("开机时启动", "Start with Windows"), null, Ui.Switch(Startup.Enabled, v => Startup.Enabled = v), ""),
            Ui.Row(S.T("保存历史记录", "Keep a history of dictations"), S.T("只存在这台电脑上，随时可以清空。", "Kept on this computer only; clear it any time."), Ui.Switch(Prefs.SaveHistory, v => { Prefs.SaveHistory = v; Changed(); }), ""),
            Ui.Row(S.T("界面语言", "Language of Cadabra"), S.T("重新打开窗口后生效。", "Applies to windows opened from now on."),
                   Ui.Choice(Enum.GetValues<UILanguage>(), l => l.Title(), Prefs.UiLanguage, l => { Prefs.UiLanguage = l; Changed(); }), "")));
        return panel;
    }

    W.UIElement Correction()
    {
        var panel = new WC.StackPanel();
        var intro = Ui.Text(S.T("识别完再用本机的大模型检查一遍，改正听错的词（同音字、听错的英文、专有名词）。模型在这台电脑上运行，文字不会发到任何地方；只有下载模型时会联网。",
                                "After recognition, a language model on this computer checks the text for misheard words (homophones, English heard wrong, names). It runs here and nothing is sent anywhere; the only network use is downloading the model."), 13, secondary: true);
        intro.Margin = new W.Thickness(0, 0, 0, 14);
        panel.Children.Add(intro);
        var state = new WC.StackPanel();
        state.Children.Add(Ui.Detach(correctionStatus));
        state.Children.Add(Ui.Detach(progress));
        var stateRow = Ui.Row(S.T("状态", "Status"), null, Ui.Detach(download), "");
        ((WC.StackPanel)stateRow.Children.OfType<WC.StackPanel>().First()).Children.Add(state);
        panel.Children.Add(Ui.Card(
            Ui.Row(S.T("用大模型纠错", "Correct with a language model"), null, Ui.Switch(Prefs.Correction, v => { Prefs.Correction = v; Changed(); app.ApplyCorrection(); UpdateFrom(app); }), ""),
            Ui.Row(S.T("模型", "Model"), S.T("Cadabra 按这台电脑的内存推荐。", "Recommended for this computer's memory."),
                   Ui.Choice(Enum.GetValues<CorrectionModel>(), m => m.Title(), Prefs.CorrectionModel, m => { Prefs.CorrectionModel = m; Changed(); app.ApplyCorrection(); UpdateFrom(app); }, 320), ""),
            stateRow,
            Ui.Row(S.T("把说的话翻译成英文再输入", "Translate what I say into English"),
                   S.T("每句识别完都用这个模型完整翻译成英文再粘贴；本来就是英文的照原样。也可以在托盘面板里切换。", "Each dictation is translated into English by this model before it is pasted; English stays as it is. Also switchable in the tray panel."),
                   Ui.Switch(Prefs.TranslateToEnglish, v => { Prefs.TranslateToEnglish = v; Changed(); }), "")));
        var note = Ui.Text(S.T("有显卡时模型跑在显卡上（Vulkan）；显存放不下时，每个字都要用的部分放显卡、其余放内存；没有显卡就用 CPU，会慢一些。纠错超过十几秒没结果就用原文。",
                               "With a graphics card the model runs on it (Vulkan); when it doesn't fit, the part every word uses goes on the card and the rest in memory; without one it uses the CPU, which is slower. If correction takes more than about ten seconds, the text goes in as recognized."), 12, secondary: true);
        note.Margin = new W.Thickness(2, 10, 0, 0);
        panel.Children.Add(note);
        return panel;
    }

    W.UIElement Vocabulary()
    {
        var panel = new WC.StackPanel();
        var words = new WC.TextBox { Text = Prefs.Vocabulary, AcceptsReturn = true, TextWrapping = W.TextWrapping.Wrap, MinHeight = 96, MaxHeight = 200, VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto, Margin = new W.Thickness(0, 4, 0, 12) };
        words.LostFocus += (_, _) => { if (Prefs.Vocabulary != words.Text) { Prefs.Vocabulary = words.Text.Replace("\r\n", "\n"); Changed(); } };
        var wordsBlock = new WC.StackPanel();
        wordsBlock.Children.Add(Ui.Row(S.T("常用词", "Your words"), S.T("人名、产品名、术语，用逗号或换行隔开。识别时会优先认出这些词，纠错时也会参考。", "Names, products, terms, separated by commas or new lines. Recognition favours them, and correction takes them into account."), null, ""));
        wordsBlock.Children.Add(words);
        panel.Children.Add(Ui.Card(wordsBlock,
            Ui.Row(S.T("优先认出这些词和学到的英文词", "Favour these words and learned English words"), null, Ui.Switch(Prefs.Hotwords, v => { Prefs.Hotwords = v; Changed(); }), ""),
            Ui.Row(S.T("参考光标附近的文字", "Use the text around the cursor"), S.T("只用于这一次听写，不保存。", "For that dictation only, never kept."), Ui.Switch(Prefs.UseContext, v => { Prefs.UseContext = v; Changed(); }), "")));

        panel.Children.Add(Ui.Heading(S.T("学到的修正", "Learned fixes")));
        var grid = new WC.GridView();
        grid.Columns.Add(new WC.GridViewColumn { Header = S.T("识别成", "Heard"), DisplayMemberBinding = new W.Data.Binding("Heard"), Width = 220 });
        grid.Columns.Add(new WC.GridViewColumn { Header = S.T("改成", "Meant"), DisplayMemberBinding = new W.Data.Binding("Meant"), Width = 240 });
        grid.Columns.Add(new WC.GridViewColumn { Header = S.T("次数", "Times"), DisplayMemberBinding = new W.Data.Binding("Count"), Width = 80 });
        learned.View = grid;
        learned.Margin = new W.Thickness(0, 4, 0, 8);
        FillLearned();
        var buttons = new WC.StackPanel { Orientation = WC.Orientation.Horizontal, Margin = new W.Thickness(0, 0, 0, 10) };
        buttons.Children.Add(Ui.Button(S.T("删除选中", "Delete selected"), () =>
        {
            foreach (var fix in learned.SelectedItems.Cast<LearnedFix>().ToList()) app.Learned.Delete(fix.Id);
        }));
        var folder = Ui.Button(S.T("打开数据文件夹", "Open data folder"), () => { Directory.CreateDirectory(Paths.Data); Ui.Open(Paths.Data); });
        folder.Margin = new W.Thickness(8, 0, 0, 0);
        buttons.Children.Add(folder);
        var list = new WC.StackPanel();
        list.Children.Add(Ui.Detach(learned));
        list.Children.Add(buttons);
        panel.Children.Add(Ui.Card(
            Ui.Row(S.T("从我对听写结果的修改中学习", "Learn from my fixes to dictated text"),
                   S.T("刚打进去的字被你改掉时，Cadabra 记下改了什么（只记改动的词）。同样的修改做过两次就会自动套用。Mac 上的 learned.json 可以复制到数据文件夹。", "When you fix words right after they were typed, Cadabra notes the change (just those words). A fix made twice is applied from then on. A learned.json from the Mac can be copied into the data folder."),
                   Ui.Switch(Prefs.LearnFromEdits, v => { Prefs.LearnFromEdits = v; Changed(); }), ""),
            list));
        return panel;
    }

    W.UIElement About()
    {
        var panel = new WC.StackPanel();
        var top = new WC.StackPanel { Orientation = WC.Orientation.Horizontal, Margin = new W.Thickness(0, 4, 0, 16) };
        top.Children.Add(Ui.Mark(72));
        var words = new WC.StackPanel { Margin = new W.Thickness(18, 0, 0, 0), VerticalAlignment = W.VerticalAlignment.Center };
        words.Children.Add(Ui.Text($"Cadabra {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}", 22, strong: true));
        words.Children.Add(Ui.Text(S.T("开口说，剩下的交给 AI。", "Say the word. AI does the rest."), 14, secondary: true));
        top.Children.Add(words);
        panel.Children.Add(top);
        panel.Children.Add(Ui.Card(
            Ui.Row(S.T("全在这台电脑上", "All on this computer"), S.T("SenseVoice 识别，可选本机大模型纠错。录音和文字都不离开这台电脑。", "SenseVoice for speech, an optional local model for correction. Neither the audio nor the text leaves this computer."), null, ""),
            UpdateRow(),
            Ui.Row(S.T("每周自动检查一次", "Check automatically once a week"),
                   S.T("只问 GitHub 有没有新版本；有就在后台下载，按 GitHub 给的 SHA-256 校验，你点「重启并更新」才会安装。设置和历史记录不受影响。", "Only asks GitHub whether there is a newer version; if so, it is downloaded in the background and checked against the SHA-256 GitHub lists, and installed only when you click Restart and Update. Settings and history stay."),
                   Ui.Switch(Prefs.CheckUpdatesWeekly, v => { Prefs.CheckUpdatesWeekly = v; Changed(); }), ""),
            Ui.Row("GitHub", "github.com/phg1024/Cadabra", Ui.Button(S.T("打开", "Open"), () => Ui.Open("https://github.com/phg1024/Cadabra")), ""),
            Ui.Row(S.T("日志", "Log"), S.T("日志里只有时间和状态，没有听写的文字。", "The log has times and states, never the dictated text."),
                   Ui.Button(S.T("打开", "Open"), () => { if (File.Exists(Cadabra.Log.FilePath)) Ui.Open(Cadabra.Log.FilePath); }), "")));
        return panel;
    }

    W.UIElement UpdateRow()
    {
        var row = Ui.Row(S.T("更新", "Updates"), null, Ui.Detach(updateButton), "");
        ((WC.StackPanel)row.Children.OfType<WC.StackPanel>().First()).Children.Add(Ui.Detach(updateStatus));
        ShowUpdate();
        return row;
    }

    void ShowUpdate()
    {
        var updater = Updater.Shared;
        var version = updater.Release?.Version;
        updateButton.Content = updater.Status == Updater.State.Ready ? S.T("重启并更新", "Restart and Update") : S.T("检查更新", "Check for Updates");
        updateButton.IsEnabled = updater.Status is not (Updater.State.Checking or Updater.State.Downloading);
        updateStatus.Text = updater.Status switch
        {
            Updater.State.Checking => S.T("正在检查…", "Checking…"),
            Updater.State.UpToDate => S.T($"已经是最新版本（{Updater.Current}）。", $"Up to date ({Updater.Current})."),
            Updater.State.Downloading => S.T($"正在下载 {version}… {updater.Progress:P0}", $"Downloading {version}… {updater.Progress:P0}"),
            Updater.State.Ready => S.T($"{version} 已下载并校验，点「重启并更新」安装。", $"{version} is downloaded and checked. Click Restart and Update to install it."),
            Updater.State.Failed => updater.Error ?? S.T("检查失败", "The check failed"),
            _ => S.T($"现在是 {Updater.Current}。", $"This is {Updater.Current}."),
        };
    }

    void FillLearned()
    {
        learned.Items.Clear();
        foreach (var fix in app.Learned.Fixes.OrderByDescending(f => f.LastSeen)) learned.Items.Add(fix);
    }

    /// <summary>Takes on the app's current state (called whenever it changes).</summary>
    public void UpdateFrom(AppController app)
    {
        status.Text = app.StatusLine;
        ShowUpdate();
        var corrector = Corrector.Shared;
        download.Visibility = Prefs.Correction && corrector.Status is Corrector.State.NeedsDownload or Corrector.State.Downloading or Corrector.State.Failed ? W.Visibility.Visible : W.Visibility.Collapsed;
        download.Content = corrector.Status == Corrector.State.Downloading ? S.T("取消下载", "Cancel") : S.T("下载模型", "Download");
        progress.Visibility = corrector.Status == Corrector.State.Downloading ? W.Visibility.Visible : W.Visibility.Collapsed;
        progress.Value = Math.Clamp(corrector.DownloadProgress, 0, 1);
        correctionStatus.Text = corrector.Status switch
        {
            Corrector.State.Off => S.T("纠错已关闭。", "Correction is off."),
            Corrector.State.NeedsDownload => S.T($"需要先下载模型（{Prefs.CorrectionModel.Bytes() / 1e9:0.#} GB，来自 Hugging Face）。", $"The model needs downloading first ({Prefs.CorrectionModel.Bytes() / 1e9:0.#} GB, from Hugging Face)."),
            Corrector.State.Downloading => S.T($"正在下载… {corrector.DownloadProgress:P0}", $"Downloading… {corrector.DownloadProgress:P0}"),
            Corrector.State.Loading => S.T("正在加载模型…", "Loading the model…"),
            Corrector.State.Ready => S.T("纠错已就绪。", "Correction is ready."),
            _ => corrector.Error ?? S.T("出错了", "Something went wrong"),
        };
    }
}

/// <summary>Recent dictations, searchable; fixing one here teaches Cadabra the fix at once.</summary>
internal sealed class HistoryWindow : W.Window
{
    readonly AppController app;
    readonly WC.ListBox list = new() { BorderThickness = new W.Thickness(0), Background = WM.Brushes.Transparent };
    readonly WC.TextBox search = new() { MinWidth = 260 };
    readonly WC.TextBox editor = new() { AcceptsReturn = true, TextWrapping = W.TextWrapping.Wrap, MinHeight = 90, VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto };
    HistoryEntry? selected;

    public HistoryWindow(AppController app)
    {
        this.app = app;
        Ui.Prepare(this);
        Title = S.T("Cadabra 历史记录", "Cadabra History");
        Width = 760; Height = 640; MinWidth = 520; MinHeight = 420;
        WindowStartupLocation = W.WindowStartupLocation.CenterScreen;

        var root = new WC.Grid { Margin = new W.Thickness(24, 16, 24, 20) };
        root.RowDefinitions.Add(new WC.RowDefinition { Height = W.GridLength.Auto });
        root.RowDefinitions.Add(new WC.RowDefinition { Height = new W.GridLength(1, W.GridUnitType.Star) });
        root.RowDefinitions.Add(new WC.RowDefinition { Height = W.GridLength.Auto });

        var top = new WC.DockPanel { Margin = new W.Thickness(0, 0, 0, 12) };
        var title = Ui.Text(S.T("历史记录", "History"), 28, strong: true);
        // The search box, with a magnifier and a hint while it's empty.
        var hint = Ui.Text(S.T("搜索", "Search"), 14, secondary: true);
        hint.IsHitTestVisible = false;
        hint.Margin = new W.Thickness(34, 0, 0, 0);
        hint.VerticalAlignment = W.VerticalAlignment.Center;
        var magnifier = Ui.Glyph("\uE721", 14);
        magnifier.IsHitTestVisible = false;
        magnifier.Margin = new W.Thickness(11, 0, 0, 0);
        search.Padding = new W.Thickness(30, 5, 8, 6);
        search.VerticalAlignment = W.VerticalAlignment.Center;
        search.TextChanged += (_, _) => { hint.Visibility = search.Text.Length == 0 ? W.Visibility.Visible : W.Visibility.Collapsed; Fill(); };
        var box = new WC.Grid { VerticalAlignment = W.VerticalAlignment.Center };
        box.Children.Add(search);
        box.Children.Add(magnifier);
        box.Children.Add(hint);
        WC.DockPanel.SetDock(box, WC.Dock.Right);
        top.Children.Add(box);
        top.Children.Add(title);
        root.Children.Add(top);

        var card = Ui.Card(list);
        card.Padding = new W.Thickness(4);
        WC.Grid.SetRow(card, 1);
        root.Children.Add(card);
        list.SelectionChanged += (_, _) =>
        {
            selected = (list.SelectedItem as WC.ListBoxItem)?.Tag as HistoryEntry;
            editor.Text = selected?.Text ?? "";
        };

        var bottom = new WC.StackPanel { Margin = new W.Thickness(0, 12, 0, 0) };
        bottom.Children.Add(Ui.Text(S.T("在这里改正一条，Cadabra 会马上学会这个修改。", "Fix one here and Cadabra learns the fix at once."), 12, secondary: true));
        editor.Margin = new W.Thickness(0, 6, 0, 10);
        bottom.Children.Add(editor);
        var buttons = new WC.StackPanel { Orientation = WC.Orientation.Horizontal };
        void Add(WC.Button b) { b.Margin = new W.Thickness(0, 0, 8, 0); buttons.Children.Add(b); }
        Add(Ui.Button(S.T("保存修改（并学习）", "Save the fix (and learn it)"), () => { if (selected != null && editor.Text != selected.Text) app.Edit(selected, editor.Text); }, accent: true));
        Add(Ui.Button(S.T("复制", "Copy"), () => { if (editor.Text.Length > 0) W.Clipboard.SetText(editor.Text); }));
        Add(Ui.Button(S.T("删除", "Delete"), () => { if (selected != null) app.History.Delete(selected.Id); }));
        Add(Ui.Button(S.T("全部清除", "Clear all"), () =>
        {
            if (W.MessageBox.Show(this, S.T("清除全部历史记录？", "Clear the whole history?"), "Cadabra", W.MessageBoxButton.OKCancel) == W.MessageBoxResult.OK) app.History.Clear();
        }));
        bottom.Children.Add(buttons);
        WC.Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);
        Content = root;
        Fill();
        app.History.Changed += OnChanged;
        Closed += (_, _) => app.History.Changed -= OnChanged;
    }

    void OnChanged() => Dispatcher.BeginInvoke(Fill);

    void Fill()
    {
        var query = search.Text.Trim();
        list.Items.Clear();
        foreach (var entry in app.History.Entries.Where(e => query.Length == 0 || e.Text.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            var row = new WC.StackPanel { Margin = new W.Thickness(6, 4, 6, 4) };
            row.Children.Add(Ui.Text(entry.Text.Replace('\n', ' '), 14, wrap: false));
            row.Children.Add(Ui.Text(entry.Date.ToLocalTime().ToString("g"), 12, secondary: true));
            list.Items.Add(new WC.ListBoxItem { Content = row, Tag = entry });
        }
    }
}

/// <summary>
/// What a click on the tray icon opens: the state, a button to start or finish a dictation, the latest
/// results (a click copies one), and the way to History, Settings and out. Like the Mac's menu bar window.
/// </summary>
internal sealed class TrayPanel : W.Window
{
    readonly AppController app;
    readonly WC.TextBlock status = Ui.Text("", 12, secondary: true);
    readonly WC.Button toggle;
    readonly WC.Grid translateRow = new() { Margin = new W.Thickness(2, 12, 0, 0) };
    readonly WC.Grid updateRow = new() { Margin = new W.Thickness(0, 0, 0, 12) };
    readonly WC.TextBlock updateText = Ui.Text("", 13);
    readonly WC.Primitives.ToggleButton translate;
    readonly WC.StackPanel recent = new();
    readonly WC.TextBlock note = Ui.Text("", 12, secondary: true);

    public TrayPanel(AppController app)
    {
        this.app = app;
        Ui.Prepare(this);
        Title = "Cadabra";
        WindowStyle = W.WindowStyle.None;
        ResizeMode = W.ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 360;
        SizeToContent = W.SizeToContent.Height;

        var root = new WC.StackPanel { Margin = new W.Thickness(16, 14, 16, 12) };
        var header = new WC.StackPanel { Orientation = WC.Orientation.Horizontal, Margin = new W.Thickness(0, 0, 0, 12) };
        header.Children.Add(Ui.Mark(32));
        var words = new WC.StackPanel { Margin = new W.Thickness(12, 0, 0, 0), VerticalAlignment = W.VerticalAlignment.Center, MaxWidth = 270 };
        words.Children.Add(Ui.Text("Cadabra", 15, strong: true));
        words.Children.Add(status);
        header.Children.Add(words);
        root.Children.Add(header);

        updateRow.ColumnDefinitions.Add(new WC.ColumnDefinition());
        updateRow.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });
        updateText.VerticalAlignment = W.VerticalAlignment.Center;
        updateRow.Children.Add(updateText);
        var install = Ui.Button(S.T("重启并更新", "Restart and Update"), () => { Hide(); Tray.Current?.InstallUpdate(); });
        WC.Grid.SetColumn(install, 1);
        updateRow.Children.Add(install);
        root.Children.Add(updateRow);

        toggle = Ui.Button("", () => { app.ToggleFromMenu(); Hide(); }, accent: true);
        toggle.HorizontalAlignment = W.HorizontalAlignment.Stretch;
        toggle.Padding = new W.Thickness(0, 8, 0, 9);
        root.Children.Add(toggle);

        translateRow.ColumnDefinitions.Add(new WC.ColumnDefinition());
        translateRow.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });
        var translateLabel = Ui.Text(S.T("翻译成英文", "Translate into English"), 13, wrap: false);
        translateLabel.VerticalAlignment = W.VerticalAlignment.Center;
        translateRow.Children.Add(translateLabel);
        translate = Ui.Switch(app.Prefs.TranslateToEnglish, v => { if (app.Prefs.TranslateToEnglish != v) { app.Prefs.TranslateToEnglish = v; app.PrefsChanged(); } });
        WC.Grid.SetColumn(translate, 1);
        translateRow.Children.Add(translate);
        root.Children.Add(translateRow);

        var recentTitle = Ui.Text(S.T("最近", "Recent"), 12, strong: true, secondary: true);
        recentTitle.Margin = new W.Thickness(2, 14, 0, 4);
        root.Children.Add(recentTitle);
        root.Children.Add(recent);
        note.Margin = new W.Thickness(2, 2, 0, 0);
        root.Children.Add(note);

        var line = new WC.Border { Height = 1, Margin = new W.Thickness(-16, 10, -16, 8) };
        Ui.Themed(line, WC.Border.BackgroundProperty, "CardStrokeColorDefaultBrush");
        root.Children.Add(line);
        var footer = new WC.Grid();
        for (int i = 0; i < 3; i++) footer.ColumnDefinitions.Add(new WC.ColumnDefinition());
        WC.Button Link(string text, string glyph, Action click, int column)
        {
            var content = new WC.StackPanel { Orientation = WC.Orientation.Horizontal };
            content.Children.Add(Ui.Glyph(glyph, 14));
            var label = Ui.Text(text, 13, wrap: false);
            label.Margin = new W.Thickness(8, 0, 0, 0);
            content.Children.Add(label);
            var button = new WC.Button { Content = content, Padding = new W.Thickness(8, 6, 8, 6), HorizontalAlignment = W.HorizontalAlignment.Stretch, Margin = new W.Thickness(2, 0, 2, 0) };
            button.Click += (_, _) => { Hide(); click(); };
            WC.Grid.SetColumn(button, column);
            footer.Children.Add(button);
            return button;
        }
        Link(S.T("历史", "History"), "", () => Tray.Current?.ShowHistory(), 0);
        Link(S.T("设置", "Settings"), "", () => Tray.Current?.ShowSettings(), 1);
        Link(S.T("退出", "Quit"), "", () => Tray.Current?.Quit(), 2);
        root.Children.Add(footer);
        Content = root;
        Deactivated += (_, _) => { if (!Snapshots.Running) Hide(); };
        UpdateFrom();
    }

    public void UpdateFrom()
    {
        status.Text = app.StatusLine;
        toggle.Content = app.IsRecording ? S.T("结束听写", "Finish dictation") : S.T("开始听写", "Start dictation");
        toggle.IsEnabled = app.Model == AppController.ModelState.Ready;
        translateRow.Visibility = app.Prefs.Correction ? W.Visibility.Visible : W.Visibility.Collapsed;
        updateRow.Visibility = Updater.Shared.Status == Updater.State.Ready ? W.Visibility.Visible : W.Visibility.Collapsed;
        updateText.Text = S.T($"新版本 {Updater.Shared.Release?.Version} 已下载好", $"Version {Updater.Shared.Release?.Version} is ready");
        translate.IsChecked = app.Prefs.TranslateToEnglish;
        recent.Children.Clear();
        var entries = app.History.Entries.Take(4).ToList();
        if (entries.Count == 0) recent.Children.Add(Ui.Text(S.T("还没有听写记录。", "Nothing dictated yet."), 13, secondary: true));
        foreach (var entry in entries)
        {
            var row = new WC.StackPanel();
            row.Children.Add(Ui.Text(entry.Text.Replace('\n', ' '), 13, wrap: false));
            row.Children.Add(Ui.Text(entry.Date.ToLocalTime().ToString("t"), 11, secondary: true));
            var item = new WC.Button { Content = row, HorizontalContentAlignment = W.HorizontalAlignment.Left, HorizontalAlignment = W.HorizontalAlignment.Stretch, Padding = new W.Thickness(8, 5, 8, 6), Margin = new W.Thickness(0, 1, 0, 1), BorderThickness = new W.Thickness(0), Background = WM.Brushes.Transparent, ToolTip = S.T("点一下复制", "Click to copy") };
            item.Click += (_, _) => { W.Clipboard.SetText(entry.Text); note.Text = S.T("已复制。", "Copied."); };
            recent.Children.Add(item);
        }
        note.Text = "";
    }

    /// <summary>Above the tray, near the pointer, inside the work area.</summary>
    public void ShowNearTray()
    {
        UpdateFrom();
        Show();
        UpdateLayout();
        var area = W.SystemParameters.WorkArea;
        var dpi = WM.VisualTreeHelper.GetDpi(this);
        var cursor = System.Windows.Forms.Cursor.Position;
        double x = cursor.X / dpi.DpiScaleX - ActualWidth / 2, y = area.Bottom - ActualHeight - 12;
        Left = Math.Clamp(x, area.Left + 12, area.Right - ActualWidth - 12);
        Top = Math.Max(area.Top + 12, y);
        Activate();
    }
}

/// <summary>
/// cadabra --snapshot &lt;folder&gt;: pictures of the recording bar, Settings, History and the tray panel, light
/// and dark, Chinese and English, for checking the look without a person at a PC (the tests run it).
/// </summary>
internal static class Snapshots
{
    public static bool Running { get; private set; }

    public static void Take(string folder)
    {
        try { TakeAll(folder); }
        catch (Exception e) { File.WriteAllText(Path.Combine(folder, "error.txt"), e.ToString()); throw; }
    }

    static void TakeAll(string folder)
    {
        Running = true;
        Directory.CreateDirectory(folder);
        var data = Path.Combine(folder, "data");
        Directory.CreateDirectory(data);
        Environment.SetEnvironmentVariable("CADABRA_DATA_DIR", data);
        var prefs = new Preferences { Onboarded = true, Correction = true, Vocabulary = "Cadabra, GitHub, Kubernetes" };
        Preferences.Current = prefs;
        var history = new HistoryStore(null);
        foreach (var text in new[] { "Let's ship the beta on Friday and collect feedback over the weekend.", "这个 PR 先别 merge，等测试跑完再说。", "明天下午三点开会，记得带电脑。" })
            history.Add(new Transcript(text, 3, 0.1), text);
        var app = new AppController(prefs, history);
        foreach (var (heard, meant) in new[] { ("不许", "push"), ("肯贝", "commit") }) { LearnedFixes.Shared.Learn($"说{heard}了", $"说{meant}了", LearnedFixes.ConfirmAt); }

        foreach (var language in new[] { UILanguage.Zh, UILanguage.En })
        {
            S.Override = language;
            string lang = language == UILanguage.Zh ? "zh" : "en";
            foreach (var dark in new[] { false, true })
            {
                Look.Override = dark;
                Ui.SetDark(dark);
                string mode = dark ? "dark" : "light";
                Bars(folder, $"{lang}-{mode}", dark);
                var settings = new SettingsWindow(app) { Topmost = true };
                for (int i = 0; i < settings.SectionCount; i++)
                {
                    settings.Show(i);
                    Capture(settings, Path.Combine(folder, $"settings-{i}-{lang}-{mode}.png"));
                }
                settings.Close();
                var historyWindow = new HistoryWindow(app) { Topmost = true };
                Capture(historyWindow, Path.Combine(folder, $"history-{lang}-{mode}.png"));
                historyWindow.Close();
                var panel = new TrayPanel(app);
                panel.UpdateFrom();
                Capture(panel, Path.Combine(folder, $"tray-{lang}-{mode}.png"));
                panel.Close();
            }
        }
    }

    static void Bars(string folder, string suffix, bool dark)
    {
        var levels = Enumerable.Range(0, 28).Select(i => (float)(0.25 + 0.6 * Math.Abs(Math.Sin(i * 0.7)))).ToArray();
        var states = new (string Name, Hud.State State)[]
        {
            ("recording", new(Hud.Mode.Recording, Levels: levels, Elapsed: TimeSpan.FromSeconds(4), Hint: S.T("松开结束 · Esc 取消", "Release to finish · Esc cancels"))),
            ("live", new(Hud.Mode.Recording, Levels: levels, Elapsed: TimeSpan.FromSeconds(7), Live: S.T("明天下午三点开会，记得带电脑", "Let's ship the beta on Friday and collect"))),
            ("live-mixed", new(Hud.Mode.Recording, Levels: levels, Elapsed: TimeSpan.FromSeconds(9), Live: "记得把代码 push 到 GitHub，然后跑 CI 1.5.18")),
            ("transcribing", new(Hud.Mode.Transcribing, S.T("识别中…", "Transcribing…"), Tick: 5)),
            ("done", new(Hud.Mode.Done)),
            ("message", new(Hud.Mode.Message, S.T("没有听到声音", "Didn’t hear anything"))),
        };
        foreach (var (name, state) in states)
        {
            using var bar = Hud.Render(state, dark, 1.5f);
            using var picture = new Bitmap(bar.Width + 48, bar.Height + 32);
            using (var g = Graphics.FromImage(picture))
            {
                g.Clear(dark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.FromArgb(0xF3, 0xF3, 0xF3));
                g.DrawImage(bar, 24, 16);
            }
            picture.Save(Path.Combine(folder, $"bar-{name}-{suffix}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    /// <summary>Shows <paramref name="window"/> on screen, lets it lay out and paint, and saves what the screen shows.</summary>
    static void Capture(W.Window window, string path)
    {
        window.WindowStartupLocation = W.WindowStartupLocation.Manual;
        window.Left = 40;
        window.Top = 40;
        window.Show();
        window.Activate();
        Pump(900);
        // The window as drawn, without the invisible resize borders around it.
        var hwnd = new W.Interop.WindowInteropHelper(window).Handle;
        DwmGetWindowAttribute(hwnd, 9, out var frame, Marshal.SizeOf<RECT>());   // DWMWA_EXTENDED_FRAME_BOUNDS
        var rect = Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
        using var bitmap = new Bitmap(rect.Width, rect.Height);
        using (var g = Graphics.FromImage(bitmap)) g.CopyFromScreen(rect.Location, Point.Empty, rect.Size);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    /// <summary>Runs the message loop for <paramref name="ms"/> milliseconds.</summary>
    static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            Application.DoEvents();
            W.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, W.Threading.DispatcherPriority.Background);
            Thread.Sleep(15);
        }
    }
}
