using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace AntigravityQuotaWidget
{
    internal class BucketControls
    {
        public TextBlock Pct;
        public Border Bar;
        public TextBlock Reset;
    }

    internal class BucketData
    {
        public double Fraction;
        public string ResetTime;
    }

    internal class QuotaSnapshot
    {
        public Dictionary<string, BucketData> Buckets = new Dictionary<string, BucketData>();
        public Dictionary<string, string> GroupDescriptions = new Dictionary<string, string>();
    }

    internal class WidgetState
    {
        public double? Left { get; set; }
        public double? Top { get; set; }
        public double? Width { get; set; }
        public double? Height { get; set; }
        public int? IntervalSeconds { get; set; }
        public bool? Topmost { get; set; }
    }

    public static class Program
    {
        private static readonly int[] Intervals = new int[] { 0, 300, 900, 1800 }; // Manual, 5m, 15m, 30m
        private static int _intervalIndex = 3; // default 30m
        private static string _appDir;
        private static string _statePath;
        private static string _iconPath;
        private static string _agyPath;

        private static Window _window;
        private static System.Windows.Shapes.Ellipse _statusDot;
        private static TextBlock _intervalText;
        private static System.Windows.Shapes.Path _pinIcon;
        private static TextBlock _updatedText;
        private static TextBlock _nextRefreshText;
        private static TextBlock _rightStatusText;
        private static TextBlock _geminiSubText;
        private static TextBlock _otherSubText;
        private static Dictionary<string, BucketControls> _controls;
        private static Dictionary<string, BucketData> _lastBuckets = new Dictionary<string, BucketData>();
        private static readonly BrushConverter _brushConverter = new BrushConverter();
        private static readonly double _barFullWidth = 298.0;

        private static DispatcherTimer _tickTimer;
        private static DispatcherTimer _countdownTimer;
        private static DateTime _nextRefreshAt;
        private static int _isFetching = 0;

        private const string HiddenDesktopName = "AntigravityQuotaHidden";
        private const uint DESKTOP_ALL_ACCESS = 0x000F01FF;
        private const uint HANDLE_FLAG_INHERIT = 0x00000001;
        private const int STARTF_USESHOWWINDOW = 0x00000001;
        private const int STARTF_USESTDHANDLES = 0x00000100;
        private const short SW_HIDE = 0;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private static readonly object _desktopLock = new object();
        private static IntPtr _hiddenDesktop = IntPtr.Zero;

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktopW(
            string lpszDesktop,
            IntPtr lpszDevice,
            IntPtr pDevmode,
            uint dwFlags,
            uint dwDesiredAccess,
            IntPtr lpsa);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreatePipe(
            out IntPtr hReadPipe,
            out IntPtr hWritePipe,
            ref SECURITY_ATTRIBUTES lpPipeAttributes,
            uint nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            ref SECURITY_ATTRIBUTES lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const string WindowXaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        xmlns:shell='clr-namespace:System.Windows.Shell;assembly=PresentationFramework'
        Title='Antigravity Quota Monitor'
        Width='350' Height='315'
        MinWidth='240' MinHeight='215'
        Background='#12141A'
        WindowStyle='None'
        ResizeMode='CanResize'
        ShowInTaskbar='True'
        FontFamily='Segoe UI'>

    <shell:WindowChrome.WindowChrome>
        <shell:WindowChrome CaptionHeight='32'
                            ResizeBorderThickness='6'
                            CornerRadius='0'
                            GlassFrameThickness='0'
                            UseAeroCaptionButtons='False'/>
    </shell:WindowChrome.WindowChrome>

    <Window.Resources>
        <Style x:Key='HeaderBtn' TargetType='Button'>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='Foreground' Value='#9CA3AF'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='Padding' Value='6,3'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='VerticalAlignment' Value='Center'/>
            <Setter Property='shell:WindowChrome.IsHitTestVisibleInChrome' Value='True'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Border x:Name='bg' Background='{TemplateBinding Background}' CornerRadius='4' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bg' Property='Background' Value='#262B38'/>
                                <Setter Property='Foreground' Value='#F3F4F6'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key='CloseBtn' TargetType='Button' BasedOn='{StaticResource HeaderBtn}'>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Border x:Name='bg' Background='{TemplateBinding Background}' CornerRadius='4' Padding='{TemplateBinding Padding}'>
                            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bg' Property='Background' Value='#B91C1C'/>
                                <Setter Property='Foreground' Value='#FFFFFF'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <Border BorderBrush='#2A2F3D' BorderThickness='1'>
        <DockPanel LastChildFill='True'>
            <Border DockPanel.Dock='Top' Height='32' Background='#181B23' BorderBrush='#262B38' BorderThickness='0,0,0,1' Padding='10,0,6,0'>
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='Auto'/>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='Auto'/>
                    </Grid.ColumnDefinitions>

                    <StackPanel Grid.Column='0' Orientation='Horizontal' VerticalAlignment='Center'>
                        <Ellipse x:Name='StatusDot' Width='8' Height='8' Fill='#22C55E' Margin='0,0,8,0'/>
                        <TextBlock Text='Antigravity Quota' Foreground='#E5E7EB' FontSize='12' FontWeight='SemiBold' VerticalAlignment='Center'/>
                    </StackPanel>

                    <TextBlock x:Name='VersionText' Grid.Column='1' Text='v1.1.1' Foreground='#6B7280' FontSize='10' HorizontalAlignment='Center' VerticalAlignment='Center' Margin='6,0' TextTrimming='CharacterEllipsis'/>

                    <StackPanel Grid.Column='2' Orientation='Horizontal' VerticalAlignment='Center'>
                        <Button x:Name='IntervalBtn' Style='{StaticResource HeaderBtn}' ToolTip='Click to change auto-refresh interval (Manual / 5m / 15m / 30m)' Margin='0,0,2,0'>
                            <TextBlock x:Name='IntervalText' Text='30m' FontSize='11' FontWeight='SemiBold'/>
                        </Button>
                        <Button x:Name='RefreshBtn' Style='{StaticResource HeaderBtn}' ToolTip='Refresh now (0 credits)' Margin='0,0,2,0'>
                            <Path Data='M12,4V1L8,5L12,9V6A6,6 0 0,1 18,12A6,6 0 0,1 12,18A6,6 0 0,1 6,12H4A8,8 0 0,0 12,20A8,8 0 0,0 20,12A8,8 0 0,0 12,4Z'
                                  Fill='{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}'
                                  Width='12' Height='12' Stretch='Uniform'/>
                        </Button>
                        <Button x:Name='PinBtn' Style='{StaticResource HeaderBtn}' ToolTip='Toggle Always on Top (Ctrl+Space also works)' Margin='0,0,2,0'>
                            <Path x:Name='PinIcon'
                                  Data='M16,12V4H17V2H7V4H8V12L6,14V16H11.2V22H12.8V16H18V14L16,12Z'
                                  Fill='{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}'
                                  Width='11' Height='11' Stretch='Uniform'/>
                        </Button>
                        <Button x:Name='MinBtn' Style='{StaticResource HeaderBtn}' ToolTip='Minimize' Margin='0,0,2,0'>
                            <Path Data='M4,11H20V13H4Z'
                                  Fill='{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}'
                                  Width='10' Height='10' Stretch='Uniform'/>
                        </Button>
                        <Button x:Name='CloseBtn' Style='{StaticResource CloseBtn}' ToolTip='Close'>
                            <Path Data='M19,6.41L17.59,5L12,10.59L6.41,5L5,6.41L10.59,12L5,17.59L6.41,19L12,13.41L17.59,19L19,17.59L13.41,12L19,6.41Z'
                                  Fill='{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}'
                                  Width='10' Height='10' Stretch='Uniform'/>
                        </Button>
                    </StackPanel>
                </Grid>
            </Border>

            <Border DockPanel.Dock='Bottom' Height='22' Background='#161922' BorderBrush='#232836' BorderThickness='0,1,0,0' Padding='10,0'>
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='Auto'/>
                        <ColumnDefinition Width='*'/>
                    </Grid.ColumnDefinitions>
                    <TextBlock x:Name='UpdatedText' Grid.Column='0' HorizontalAlignment='Left' Text='Loading...' Foreground='#8B93A7' FontSize='10' VerticalAlignment='Center'/>
                    <TextBlock x:Name='NextRefreshText' Grid.Column='1' HorizontalAlignment='Center' Text='' Foreground='#9CA3AF' FontSize='10' VerticalAlignment='Center' Margin='8,0'/>
                    <TextBlock x:Name='RightStatusText' Grid.Column='2' HorizontalAlignment='Right' Text='0 credits' Foreground='#6B7280' FontSize='10' VerticalAlignment='Center'/>
                </Grid>
            </Border>

            <Viewbox Stretch='Uniform' Margin='10,8,10,8'>
                <StackPanel Width='324'>
                    <Border Background='#1B1E28' BorderBrush='#2A2F3D' BorderThickness='1' CornerRadius='8' Padding='12,10' Margin='0,0,0,8'>
                        <StackPanel>
                            <Grid Margin='0,0,0,8'>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width='Auto'/>
                                    <ColumnDefinition Width='*'/>
                                </Grid.ColumnDefinitions>
                                <TextBlock Grid.Column='0' Text='Gemini Models' Foreground='#F3F4F6' FontSize='13' FontWeight='SemiBold' VerticalAlignment='Bottom' Margin='0,0,8,0'/>
                                <TextBlock x:Name='GeminiSubText' Grid.Column='1' Text='Neon / Carbon / Helium / Hydrogen' Foreground='#6B7280' FontSize='10' VerticalAlignment='Bottom' HorizontalAlignment='Right' TextTrimming='CharacterEllipsis'/>
                            </Grid>

                            <DockPanel LastChildFill='False' Margin='0,0,0,3'>
                                <TextBlock Text='5-Hour Limit' Foreground='#CBD5E1' FontSize='11' DockPanel.Dock='Left'/>
                                <TextBlock x:Name='Gemini5hPct' Text='--%' Foreground='#F9FAFB' FontSize='12' FontWeight='Bold' DockPanel.Dock='Right'/>
                            </DockPanel>
                            <Grid Height='7' Margin='0,0,0,3'>
                                <Border Background='#2A2F3D' CornerRadius='3.5'/>
                                <Border x:Name='Gemini5hBar' Background='#22C55E' CornerRadius='3.5' HorizontalAlignment='Left' Width='0'/>
                            </Grid>
                            <TextBlock x:Name='Gemini5hReset' Text='Checking...' Foreground='#8B93A7' FontSize='10' Margin='0,0,0,8'/>

                            <DockPanel LastChildFill='False' Margin='0,0,0,3'>
                                <TextBlock Text='Weekly Limit' Foreground='#CBD5E1' FontSize='11' DockPanel.Dock='Left'/>
                                <TextBlock x:Name='GeminiWkPct' Text='--%' Foreground='#F9FAFB' FontSize='12' FontWeight='Bold' DockPanel.Dock='Right'/>
                            </DockPanel>
                            <Grid Height='7' Margin='0,0,0,3'>
                                <Border Background='#2A2F3D' CornerRadius='3.5'/>
                                <Border x:Name='GeminiWkBar' Background='#22C55E' CornerRadius='3.5' HorizontalAlignment='Left' Width='0'/>
                            </Grid>
                            <TextBlock x:Name='GeminiWkReset' Text='Checking...' Foreground='#8B93A7' FontSize='10'/>
                        </StackPanel>
                    </Border>

                    <Border Background='#1B1E28' BorderBrush='#2A2F3D' BorderThickness='1' CornerRadius='8' Padding='12,10'>
                        <StackPanel>
                            <Grid Margin='0,0,0,8'>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width='Auto'/>
                                    <ColumnDefinition Width='*'/>
                                </Grid.ColumnDefinitions>
                                <TextBlock Grid.Column='0' Text='Claude &amp; GPT Models' Foreground='#F3F4F6' FontSize='13' FontWeight='SemiBold' VerticalAlignment='Bottom' Margin='0,0,8,0'/>
                                <TextBlock x:Name='OtherSubText' Grid.Column='1' Text='Opus / Sonnet' Foreground='#6B7280' FontSize='10' VerticalAlignment='Bottom' HorizontalAlignment='Right' TextTrimming='CharacterEllipsis'/>
                            </Grid>

                            <DockPanel LastChildFill='False' Margin='0,0,0,3'>
                                <TextBlock Text='5-Hour Limit' Foreground='#CBD5E1' FontSize='11' DockPanel.Dock='Left'/>
                                <TextBlock x:Name='Other5hPct' Text='--%' Foreground='#F9FAFB' FontSize='12' FontWeight='Bold' DockPanel.Dock='Right'/>
                            </DockPanel>
                            <Grid Height='7' Margin='0,0,0,3'>
                                <Border Background='#2A2F3D' CornerRadius='3.5'/>
                                <Border x:Name='Other5hBar' Background='#22C55E' CornerRadius='3.5' HorizontalAlignment='Left' Width='0'/>
                            </Grid>
                            <TextBlock x:Name='Other5hReset' Text='Checking...' Foreground='#8B93A7' FontSize='10' Margin='0,0,0,8'/>

                            <DockPanel LastChildFill='False' Margin='0,0,0,3'>
                                <TextBlock Text='Weekly Limit' Foreground='#CBD5E1' FontSize='11' DockPanel.Dock='Left'/>
                                <TextBlock x:Name='OtherWkPct' Text='--%' Foreground='#F9FAFB' FontSize='12' FontWeight='Bold' DockPanel.Dock='Right'/>
                            </DockPanel>
                            <Grid Height='7' Margin='0,0,0,3'>
                                <Border Background='#2A2F3D' CornerRadius='3.5'/>
                                <Border x:Name='OtherWkBar' Background='#22C55E' CornerRadius='3.5' HorizontalAlignment='Left' Width='0'/>
                            </Grid>
                            <TextBlock x:Name='OtherWkReset' Text='Checking...' Foreground='#8B93A7' FontSize='10'/>
                        </StackPanel>
                    </Border>
                </StackPanel>
            </Viewbox>
        </DockPanel>
    </Border>
</Window>";

        [STAThread]
        public static int Main(string[] args)
        {
            _appDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            _statePath = Path.Combine(_appDir, "widget-state.json");
            _iconPath = Path.Combine(_appDir, "quota-widget.ico");
            _agyPath = ResolveAgyPath();

            bool smokeTest = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--smoke-test", StringComparison.OrdinalIgnoreCase))
                        smokeTest = true;
                }
            }

            if (smokeTest)
            {
                return RunSmokeTest();
            }

            CloseExistingInstances();

            System.Windows.Application app = new System.Windows.Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;

            _window = LoadWindow();
            WireUpUi();
            RestoreWidgetState();
            UpdatePinVisual();
            ApplyInterval();

            _window.Loaded += delegate
            {
                int secs = Intervals[_intervalIndex];
                if (secs > 0)
                    _nextRefreshAt = DateTime.Now.AddSeconds(secs);
                _tickTimer.Start();
                _countdownTimer.Start();
                StartQuotaFetchAsync();
            };

            _window.Closing += delegate
            {
                if (_tickTimer != null) _tickTimer.Stop();
                if (_countdownTimer != null) _countdownTimer.Stop();
                SaveWidgetState();
                CleanupHiddenDesktop();
            };

            app.Run(_window);
            return 0;
        }

        private static int RunSmokeTest()
        {
            try
            {
                Window w = LoadWindow();
                if (w == null) return 2;
                QuotaSnapshot snapshot;
                string err;
                if (!FetchQuotaSync(out snapshot, out err))
                {
                    File.WriteAllText(Path.Combine(_appDir, "smoketest.log"), "FAIL: " + err);
                    return 3;
                }
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("OK buckets=" + snapshot.Buckets.Count + " groups=" + snapshot.GroupDescriptions.Count + " hiddenDesktop=" + (_hiddenDesktop != IntPtr.Zero ? "YES" : "NO"));
                foreach (KeyValuePair<string, string> gkv in snapshot.GroupDescriptions)
                {
                    string tip;
                    string sub = FormatModelSubtitle(gkv.Value, gkv.Key == "gemini" ? 38 : 30, out tip);
                    sb.AppendLine("group[" + gkv.Key + "]=" + (sub ?? "(none)"));
                }
                foreach (KeyValuePair<string, BucketData> kv in snapshot.Buckets)
                {
                    sb.AppendLine(kv.Key + "=" + Math.Round(kv.Value.Fraction * 100.0, 1).ToString(CultureInfo.InvariantCulture) + "% reset=" + kv.Value.ResetTime);
                }
                File.WriteAllText(Path.Combine(_appDir, "smoketest.log"), sb.ToString());
                CleanupHiddenDesktop();
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(_appDir, "smoketest.log"), "EXCEPTION: " + ex.ToString());
                return 4;
            }
        }

        private static void CloseExistingInstances()
        {
            try
            {
                int myPid = Process.GetCurrentProcess().Id;
                string myName = Process.GetCurrentProcess().ProcessName;
                Process[] procs = Process.GetProcessesByName(myName);
                foreach (Process p in procs)
                {
                    if (p.Id == myPid) continue;
                    try
                    {
                        if (p.CloseMainWindow())
                        {
                            if (!p.WaitForExit(1500)) p.Kill();
                        }
                        else
                        {
                            p.Kill();
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static string ResolveAgyPath()
        {
            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"agy\bin\agy.exe");
            if (File.Exists(local)) return local;

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            string[] parts = pathEnv.Split(';');
            foreach (string dir in parts)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "agy.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return local;
        }

        private static Window LoadWindow()
        {
            using (StringReader sr = new StringReader(WindowXaml))
            using (XmlReader xr = XmlReader.Create(sr))
            {
                Window w = (Window)XamlReader.Load(xr);
                if (File.Exists(_iconPath))
                {
                    try
                    {
                        w.Icon = BitmapFrame.Create(new Uri(_iconPath, UriKind.Absolute));
                    }
                    catch { }
                }
                return w;
            }
        }

        private static void WireUpUi()
        {
            _statusDot = (System.Windows.Shapes.Ellipse)_window.FindName("StatusDot");
            _intervalText = (TextBlock)_window.FindName("IntervalText");
            _pinIcon = (System.Windows.Shapes.Path)_window.FindName("PinIcon");
            _updatedText = (TextBlock)_window.FindName("UpdatedText");
            _nextRefreshText = (TextBlock)_window.FindName("NextRefreshText");
            _rightStatusText = (TextBlock)_window.FindName("RightStatusText");
            _geminiSubText = (TextBlock)_window.FindName("GeminiSubText");
            _otherSubText = (TextBlock)_window.FindName("OtherSubText");

            System.Windows.Controls.Button intervalBtn = (System.Windows.Controls.Button)_window.FindName("IntervalBtn");
            System.Windows.Controls.Button refreshBtn = (System.Windows.Controls.Button)_window.FindName("RefreshBtn");
            System.Windows.Controls.Button pinBtn = (System.Windows.Controls.Button)_window.FindName("PinBtn");
            System.Windows.Controls.Button minBtn = (System.Windows.Controls.Button)_window.FindName("MinBtn");
            System.Windows.Controls.Button closeBtn = (System.Windows.Controls.Button)_window.FindName("CloseBtn");

            _controls = new Dictionary<string, BucketControls>
            {
                { "gemini-5h", new BucketControls {
                    Pct = (TextBlock)_window.FindName("Gemini5hPct"),
                    Bar = (Border)_window.FindName("Gemini5hBar"),
                    Reset = (TextBlock)_window.FindName("Gemini5hReset") } },
                { "gemini-weekly", new BucketControls {
                    Pct = (TextBlock)_window.FindName("GeminiWkPct"),
                    Bar = (Border)_window.FindName("GeminiWkBar"),
                    Reset = (TextBlock)_window.FindName("GeminiWkReset") } },
                { "3p-5h", new BucketControls {
                    Pct = (TextBlock)_window.FindName("Other5hPct"),
                    Bar = (Border)_window.FindName("Other5hBar"),
                    Reset = (TextBlock)_window.FindName("Other5hReset") } },
                { "3p-weekly", new BucketControls {
                    Pct = (TextBlock)_window.FindName("OtherWkPct"),
                    Bar = (Border)_window.FindName("OtherWkBar"),
                    Reset = (TextBlock)_window.FindName("OtherWkReset") } }
            };

            _tickTimer = new DispatcherTimer();
            _tickTimer.Interval = TimeSpan.FromSeconds(1);
            _tickTimer.Tick += delegate
            {
                if (Interlocked.CompareExchange(ref _isFetching, 0, 0) != 0)
                {
                    _nextRefreshText.Text = "Refreshing...";
                    return;
                }
                int secs = Intervals[_intervalIndex];
                if (secs <= 0)
                {
                    _nextRefreshText.Text = "Manual";
                    return;
                }
                int rem = (int)Math.Ceiling((_nextRefreshAt - DateTime.Now).TotalSeconds);
                if (rem <= 0)
                {
                    StartQuotaFetchAsync();
                }
                else
                {
                    _nextRefreshText.Text = FormatCountdown(rem);
                }
            };

            _countdownTimer = new DispatcherTimer();
            _countdownTimer.Interval = TimeSpan.FromSeconds(30);
            _countdownTimer.Tick += delegate { RefreshCountdownsOnly(); };

            intervalBtn.Click += delegate
            {
                _intervalIndex = (_intervalIndex + 1) % Intervals.Length;
                ApplyInterval();
                SaveWidgetState();
            };

            refreshBtn.Click += delegate { StartQuotaFetchAsync(); };

            pinBtn.Click += delegate
            {
                _window.Topmost = !_window.Topmost;
                UpdatePinVisual();
                SaveWidgetState();
            };

            minBtn.Click += delegate { _window.WindowState = WindowState.Minimized; };
            closeBtn.Click += delegate { _window.Close(); };
        }

        private static System.Windows.Media.Brush MakeBrush(string hex)
        {
            return (System.Windows.Media.Brush)_brushConverter.ConvertFromString(hex);
        }

        private static string FormatIntervalLabel(int seconds)
        {
            if (seconds <= 0) return "Manual";
            return seconds < 60 ? (seconds + "s") : ((seconds / 60) + "m");
        }

        private static string FormatCountdown(int seconds)
        {
            if (seconds <= 0) return "Manual";
            if (seconds >= 60)
                return string.Format("Refreshes in {0}m {1:00}s", seconds / 60, seconds % 60);
            return "Refreshes in " + seconds + "s";
        }

        private static void ApplyInterval()
        {
            int secs = Intervals[_intervalIndex];
            string label = FormatIntervalLabel(secs);
            _intervalText.Text = label;
            if (secs > 0)
            {
                _nextRefreshAt = DateTime.Now.AddSeconds(secs);
                if (_nextRefreshText != null && Interlocked.CompareExchange(ref _isFetching, 0, 0) == 0)
                    _nextRefreshText.Text = FormatCountdown(secs);
                _rightStatusText.Text = "Auto " + label + " | 0 credits";
            }
            else
            {
                if (_nextRefreshText != null && Interlocked.CompareExchange(ref _isFetching, 0, 0) == 0)
                    _nextRefreshText.Text = "Manual";
                _rightStatusText.Text = "Manual | 0 credits";
            }
        }

        private static void UpdatePinVisual()
        {
            _pinIcon.Fill = MakeBrush(_window.Topmost ? "#FB923C" : "#9CA3AF");
        }

        private static void RestoreWidgetState()
        {
            if (!File.Exists(_statePath)) return;
            try
            {
                string raw = File.ReadAllText(_statePath, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                WidgetState state = ser.Deserialize<WidgetState>(raw);
                if (state == null) return;

                if (state.Width.HasValue && state.Width.Value >= _window.MinWidth)
                    _window.Width = state.Width.Value;
                if (state.Height.HasValue && state.Height.Value >= _window.MinHeight)
                    _window.Height = state.Height.Value;

                double vLeft = SystemParameters.VirtualScreenLeft;
                double vTop = SystemParameters.VirtualScreenTop;
                double vRight = vLeft + SystemParameters.VirtualScreenWidth;
                double vBottom = vTop + SystemParameters.VirtualScreenHeight;

                if (state.Left.HasValue && state.Top.HasValue)
                {
                    double l = state.Left.Value;
                    double t = state.Top.Value;
                    if (l >= (vLeft - 50) && l <= (vRight - 80) && t >= (vTop - 20) && t <= (vBottom - 80))
                    {
                        _window.WindowStartupLocation = WindowStartupLocation.Manual;
                        _window.Left = l;
                        _window.Top = t;
                    }
                }

                if (state.IntervalSeconds.HasValue && state.IntervalSeconds.Value == 0)
                {
                    _intervalIndex = 0; // Remember Manual only
                }
                else
                {
                    _intervalIndex = 3; // Default 30m on startup
                }

                if (state.Topmost.HasValue)
                    _window.Topmost = state.Topmost.Value;
            }
            catch { }
        }

        private static void SaveWidgetState()
        {
            try
            {
                if (_window.WindowState != WindowState.Normal) return;
                WidgetState state = new WidgetState
                {
                    Left = Math.Round(_window.Left),
                    Top = Math.Round(_window.Top),
                    Width = Math.Round(_window.Width),
                    Height = Math.Round(_window.Height),
                    IntervalSeconds = Intervals[_intervalIndex],
                    Topmost = _window.Topmost
                };
                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.WriteAllText(_statePath, ser.Serialize(state), Encoding.ASCII);
            }
            catch { }
        }

        private static string GetBarColor(double pct)
        {
            if (pct >= 50.0) return "#22C55E";
            if (pct >= 20.0) return "#F59E0B";
            return "#EF4444";
        }

        private static string FormatResetText(string resetTimeStr)
        {
            if (string.IsNullOrWhiteSpace(resetTimeStr))
                return "Quota available";

            DateTimeOffset utc;
            if (!DateTimeOffset.TryParse(resetTimeStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out utc))
                return "Quota available";

            if (utc.Year <= 1971)
                return "Quota available";

            DateTimeOffset local = utc.ToLocalTime();
            TimeSpan diff = local - DateTimeOffset.Now;
            if (diff.TotalSeconds <= 0)
                return "Refreshing soon...";

            if (diff.TotalDays >= 1.0)
            {
                int d = (int)Math.Floor(diff.TotalDays);
                int h = diff.Hours;
                return string.Format("Resets {0} ({1}d {2}h)", local.ToString("ddd dd MMM HH:mm"), d, h);
            }
            else
            {
                int h = (int)Math.Floor(diff.TotalHours);
                int m = diff.Minutes;
                if (h > 0)
                    return string.Format("Resets {0} (in {1}h {2}m)", local.ToString("HH:mm"), h, m);
                return string.Format("Resets {0} (in {1}m)", local.ToString("HH:mm"), m);
            }
        }

        private static string FormatModelSubtitle(string description, int maxChars, out string tooltip)
        {
            tooltip = null;
            if (string.IsNullOrWhiteSpace(description)) return null;

            string cleaned = description.Trim();
            int colonIdx = cleaned.IndexOf(':');
            if (colonIdx >= 0 && colonIdx < 40)
                cleaned = cleaned.Substring(colonIdx + 1).Trim();
            if (string.IsNullOrWhiteSpace(cleaned)) return null;

            tooltip = cleaned;

            string[] rawParts = cleaned.Split(',');
            List<string> names = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in rawParts)
            {
                string item = raw.Trim();
                if (string.IsNullOrEmpty(item)) continue;
                if (item.StartsWith("Gemini ", StringComparison.OrdinalIgnoreCase))
                    item = item.Substring(7).Trim();
                else if (item.StartsWith("Claude ", StringComparison.OrdinalIgnoreCase))
                    item = item.Substring(7).Trim();

                if (string.IsNullOrEmpty(item)) continue;
                if (seen.Add(item))
                    names.Add(item);
            }

            if (names.Count == 0) return null;

            StringBuilder sb = new StringBuilder();
            int included = 0;
            for (int i = 0; i < names.Count; i++)
            {
                string candidate = (included == 0) ? names[i] : (sb.ToString() + " / " + names[i]);
                int remainingAfter = names.Count - (i + 1);
                int reserve = remainingAfter > 0 ? (" +" + remainingAfter).Length : 0;
                if (included > 0 && candidate.Length + reserve > maxChars)
                    break;
                if (included > 0) sb.Append(" / ");
                sb.Append(names[i]);
                included++;
            }

            int omitted = names.Count - included;
            if (omitted > 0)
                sb.Append(" +").Append(omitted);

            return sb.ToString();
        }

        private static void ApplyGroupSubtitles(Dictionary<string, string> descriptions)
        {
            if (descriptions == null) return;
            string desc;
            if (_geminiSubText != null && descriptions.TryGetValue("gemini", out desc))
            {
                string tip;
                string sub = FormatModelSubtitle(desc, 38, out tip);
                if (!string.IsNullOrEmpty(sub))
                {
                    _geminiSubText.Text = sub;
                    _geminiSubText.ToolTip = tip;
                }
            }
            if (_otherSubText != null && descriptions.TryGetValue("3p", out desc))
            {
                string tip;
                string sub = FormatModelSubtitle(desc, 30, out tip);
                if (!string.IsNullOrEmpty(sub))
                {
                    _otherSubText.Text = sub;
                    _otherSubText.ToolTip = tip;
                }
            }
        }

        private static void ApplyBucketUi(string id, double fraction, string resetTimeStr)
        {
            BucketControls c;
            if (!_controls.TryGetValue(id, out c)) return;
            double pct = Math.Max(0.0, Math.Min(100.0, fraction * 100.0));
            c.Pct.Text = (pct == 100.0 || pct == 0.0)
                ? string.Format("{0:0}%", pct)
                : string.Format("{0:0.0}%", pct);
            c.Bar.Width = Math.Round(_barFullWidth * (pct / 100.0), 1);
            c.Bar.Background = MakeBrush(GetBarColor(pct));
            c.Reset.Text = FormatResetText(resetTimeStr);
        }

        private static void RefreshCountdownsOnly()
        {
            foreach (KeyValuePair<string, BucketData> kv in _lastBuckets)
            {
                BucketControls c;
                if (_controls.TryGetValue(kv.Key, out c))
                    c.Reset.Text = FormatResetText(kv.Value.ResetTime);
            }
        }

        private static bool EnsureHiddenDesktop()
        {
            lock (_desktopLock)
            {
                if (_hiddenDesktop != IntPtr.Zero) return true;
                _hiddenDesktop = CreateDesktopW(
                    HiddenDesktopName,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    0,
                    DESKTOP_ALL_ACCESS,
                    IntPtr.Zero);
                return _hiddenDesktop != IntPtr.Zero;
            }
        }

        private static void CleanupHiddenDesktop()
        {
            lock (_desktopLock)
            {
                if (_hiddenDesktop != IntPtr.Zero)
                {
                    try { CloseDesktop(_hiddenDesktop); } catch { }
                    _hiddenDesktop = IntPtr.Zero;
                }
            }
        }

        private static bool RunOnHiddenDesktop(string exePath, string arguments, int timeoutMs, out string stdout, out int exitCode, out string error)
        {
            stdout = "";
            exitCode = -1;
            error = null;

            IntPtr hReadOut = IntPtr.Zero;
            IntPtr hWriteOut = IntPtr.Zero;
            IntPtr hNullIn = IntPtr.Zero;
            IntPtr hNullErr = IntPtr.Zero;
            PROCESS_INFORMATION pi = new PROCESS_INFORMATION();

            try
            {
                bool hasHiddenDesktop = EnsureHiddenDesktop();

                SECURITY_ATTRIBUTES saInherit = new SECURITY_ATTRIBUTES();
                saInherit.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
                saInherit.lpSecurityDescriptor = IntPtr.Zero;
                saInherit.bInheritHandle = true;

                if (!CreatePipe(out hReadOut, out hWriteOut, ref saInherit, 0))
                {
                    error = "CreatePipe failed (" + Marshal.GetLastWin32Error() + ")";
                    return false;
                }
                SetHandleInformation(hReadOut, HANDLE_FLAG_INHERIT, 0);

                hNullIn = CreateFileW("NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, ref saInherit, OPEN_EXISTING, 0, IntPtr.Zero);
                hNullErr = CreateFileW("NUL", GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, ref saInherit, OPEN_EXISTING, 0, IntPtr.Zero);

                STARTUPINFO si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                si.lpDesktop = hasHiddenDesktop ? ("WinSta0\\" + HiddenDesktopName) : null;
                si.dwFlags = STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW;
                si.wShowWindow = SW_HIDE;
                si.hStdInput = (hNullIn != IntPtr.Zero && hNullIn != INVALID_HANDLE_VALUE) ? hNullIn : IntPtr.Zero;
                si.hStdOutput = hWriteOut;
                si.hStdError = (hNullErr != IntPtr.Zero && hNullErr != INVALID_HANDLE_VALUE) ? hNullErr : IntPtr.Zero;

                StringBuilder cmdLine = new StringBuilder("\"" + exePath + "\" " + arguments);
                bool ok = CreateProcessW(
                    exePath,
                    cmdLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    true,
                    CREATE_NO_WINDOW,
                    IntPtr.Zero,
                    _appDir,
                    ref si,
                    out pi);

                if (!ok)
                {
                    error = "CreateProcess failed (" + Marshal.GetLastWin32Error() + ")";
                    return false;
                }

                // Close parent-side child handles immediately so EOF is observed on stdout pipe
                if (hWriteOut != IntPtr.Zero) { CloseHandle(hWriteOut); hWriteOut = IntPtr.Zero; }
                if (hNullIn != IntPtr.Zero && hNullIn != INVALID_HANDLE_VALUE) { CloseHandle(hNullIn); hNullIn = IntPtr.Zero; }
                if (hNullErr != IntPtr.Zero && hNullErr != INVALID_HANDLE_VALUE) { CloseHandle(hNullErr); hNullErr = IntPtr.Zero; }

                // Read stdout on a helper thread so we can enforce process timeout cleanly
                IntPtr readHandleForThread = hReadOut;
                hReadOut = IntPtr.Zero; // ownership transferred to SafeFileHandle
                string captured = "";
                Thread reader = new Thread(delegate()
                {
                    try
                    {
                        using (SafeFileHandle sfh = new SafeFileHandle(readHandleForThread, true))
                        using (FileStream fs = new FileStream(sfh, FileAccess.Read, 4096, false))
                        using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                        {
                            captured = sr.ReadToEnd();
                        }
                    }
                    catch { }
                });
                reader.IsBackground = true;
                reader.Start();

                uint waitResult = WaitForSingleObject(pi.hProcess, (uint)timeoutMs);
                if (waitResult != WAIT_OBJECT_0)
                {
                    try { TerminateProcess(pi.hProcess, 1); } catch { }
                    reader.Join(500);
                    error = "Timeout fetching quota";
                    return false;
                }

                uint rawExit = 0;
                GetExitCodeProcess(pi.hProcess, out rawExit);
                exitCode = (int)rawExit;

                reader.Join(2000);
                stdout = captured;
                return true;
            }
            finally
            {
                if (hReadOut != IntPtr.Zero) CloseHandle(hReadOut);
                if (hWriteOut != IntPtr.Zero) CloseHandle(hWriteOut);
                if (hNullIn != IntPtr.Zero && hNullIn != INVALID_HANDLE_VALUE) CloseHandle(hNullIn);
                if (hNullErr != IntPtr.Zero && hNullErr != INVALID_HANDLE_VALUE) CloseHandle(hNullErr);
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            }
        }

        private static bool FetchQuotaSync(out QuotaSnapshot result, out string error)
        {
            result = null;
            error = null;

            if (!File.Exists(_agyPath))
            {
                error = "agy.exe not found";
                return false;
            }

            try
            {
                string stdout;
                int exitCode;
                string runErr;
                if (!RunOnHiddenDesktop(_agyPath, "usage --json", 25000, out stdout, out exitCode, out runErr))
                {
                    error = runErr ?? "Failed to launch agy";
                    return false;
                }

                if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                {
                    error = "Error (exit " + exitCode + ")";
                    return false;
                }

                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.DeserializeObject(stdout) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("command"))
                {
                    error = "Unexpected JSON";
                    return false;
                }
                Dictionary<string, object> cmd = root["command"] as Dictionary<string, object>;
                Dictionary<string, object> data = cmd != null && cmd.ContainsKey("data") ? cmd["data"] as Dictionary<string, object> : null;
                object[] groups = data != null && data.ContainsKey("groups") ? data["groups"] as object[] : null;
                if (groups == null)
                {
                    error = "No quota groups";
                    return false;
                }

                QuotaSnapshot snapshot = new QuotaSnapshot();
                foreach (object gObj in groups)
                {
                    Dictionary<string, object> g = gObj as Dictionary<string, object>;
                    if (g == null || !g.ContainsKey("buckets")) continue;
                    object[] buckets = g["buckets"] as object[];
                    if (buckets == null) continue;

                    string groupKey = null;
                    foreach (object bObj in buckets)
                    {
                        Dictionary<string, object> b = bObj as Dictionary<string, object>;
                        if (b == null || !b.ContainsKey("id")) continue;
                        string id = Convert.ToString(b["id"]);
                        if (groupKey == null)
                        {
                            if (id.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)) groupKey = "gemini";
                            else if (id.StartsWith("3p-", StringComparison.OrdinalIgnoreCase)) groupKey = "3p";
                        }
                        double frac = b.ContainsKey("remaining_fraction") ? Convert.ToDouble(b["remaining_fraction"], CultureInfo.InvariantCulture) : 0.0;
                        string rt = b.ContainsKey("reset_time") ? Convert.ToString(b["reset_time"]) : "";
                        snapshot.Buckets[id] = new BucketData { Fraction = frac, ResetTime = rt };
                    }

                    if (groupKey != null && g.ContainsKey("description"))
                    {
                        string gDesc = Convert.ToString(g["description"]);
                        if (!string.IsNullOrWhiteSpace(gDesc))
                            snapshot.GroupDescriptions[groupKey] = gDesc;
                    }
                }
                result = snapshot;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void StartQuotaFetchAsync()
        {
            if (Interlocked.CompareExchange(ref _isFetching, 1, 0) != 0)
                return;

            _statusDot.Fill = MakeBrush("#F59E0B");
            _nextRefreshText.Text = "Refreshing...";

            ThreadPool.QueueUserWorkItem(delegate
            {
                QuotaSnapshot snapshot;
                string error;
                bool ok = FetchQuotaSync(out snapshot, out error);

                Interlocked.Exchange(ref _isFetching, 0);

                if (_window == null) return;
                try
                {
                    _window.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        int secs = Intervals[_intervalIndex];
                        if (secs > 0)
                        {
                            _nextRefreshAt = DateTime.Now.AddSeconds(secs);
                            _nextRefreshText.Text = FormatCountdown(secs);
                        }
                        else
                        {
                            _nextRefreshText.Text = "Manual";
                        }

                        if (!ok || snapshot == null)
                        {
                            _statusDot.Fill = MakeBrush("#EF4444");
                            _updatedText.Text = string.IsNullOrEmpty(error) ? "Refresh failed" : error;
                            return;
                        }

                        _lastBuckets = snapshot.Buckets;
                        ApplyGroupSubtitles(snapshot.GroupDescriptions);
                        foreach (KeyValuePair<string, BucketData> kv in snapshot.Buckets)
                        {
                            ApplyBucketUi(kv.Key, kv.Value.Fraction, kv.Value.ResetTime);
                        }
                        _statusDot.Fill = MakeBrush("#22C55E");
                        _updatedText.Text = "Updated " + DateTime.Now.ToString("HH:mm:ss");
                    }));
                }
                catch { }
            });
        }
    }
}
