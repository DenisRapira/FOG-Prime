using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FOG.WebView2;
using Microsoft.Web.WebView2.Core;

internal static class DockReview
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint attributes);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X,Y,Width,Height,Cols,Rows,Attributes,Flags;
        public short Show, Count;
        public nint Bytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public uint Id, ThreadId; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool CreateProcess(string app, string line, nint pa, nint ta, bool inherit, uint flags, nint env, string? dir, ref Startup startup, out ProcessInfo pi);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint timeout);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint handle,out int result);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds box);
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    private static Rect Box(Window w)
    {
        if (!GetWindowRect(new WindowInteropHelper(w).Handle, out var r)) throw new InvalidOperationException("Missing HWND");
        return new Rect(r.Left, r.Top, r.Right-r.Left, r.Bottom-r.Top);
    }

    // Neither the singleton entry point nor the normal network callbacks run on this private desktop.
    internal static int Run(string suite, string path)
    {
        var name = "FOGReview-" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktop(name,0,0,0,0x1ff,0);
        if (desktop == 0) throw new Win32Exception();
        try
        {
            var init = new Startup { Size=Marshal.SizeOf<Startup>(), Desktop=name };
            var app = Environment.ProcessPath!;
            var dll = Path.GetFileNameWithoutExtension(app)=="dotnet" ? " \""+typeof(DockReview).Assembly.Location+"\"" : "";
            string line = $"\"{app}\"{dll} isolated-ui {suite} \"{Path.GetFullPath(path)}\"";
            if (!CreateProcess(app,line,0,0,false,0x08000000,0,null,ref init,out var pi)) throw new Win32Exception();
            try
            {
                if (WaitForSingleObject(pi.Process,104000)!=0 || !GetExitCodeProcess(pi.Process,out int result))
                    throw new TimeoutException("Desktop test stalled");
                Console.WriteLine(File.ReadAllText(Path.Combine(path,"review.txt")));
                return result;
            }
            finally { CloseHandle(pi.Thread); CloseHandle(pi.Process); }
        }
        finally { CloseDesktop(desktop); }
    }

    internal static int Review(string suite, string path)
    {
        Directory.CreateDirectory(path);
        using var log = new StreamWriter(Path.Combine(path,"review.txt")) {AutoFlush=true};
        Console.SetOut(log);
        Console.SetError(log);
        using var watchdog = new System.Threading.Timer(_=>Environment.Exit(3),null,98000,Timeout.Infinite);
        if (suite=="desktop-home") return HomeTests.RunSuite([path]);
        if (suite=="desktop-deep") return DeepChecks.RunSuite();
        if (suite!="dock") throw new ArgumentOutOfRangeException(nameof(suite));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await Inspect(Directory.CreateDirectory(path).FullName); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static int checks, failures;
    private static void Check(bool ok,string label)
    {
        checks++;
        if (!ok) failures++;
        Console.WriteLine((ok ? "PASS " : "FAIL ")+label);
    }

    private static T? Descendant<T>(DependencyObject node) where T:DependencyObject
    {
        if (node is T result) return result;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if (Descendant<T>(VisualTreeHelper.GetChild(node,i)) is { } child) return child;
        return null;
    }

    private static void Press(Window window, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),Environment.TickCount,key)
            { RoutedEvent=Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(e);
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Inspect(string path)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var main = new MainWindow();
        main.Loaded -= typeof(MainWindow).GetMethod("OnLoaded", flags)!.CreateDelegate<RoutedEventHandler>(main);
        main.Closing -= typeof(MainWindow).GetMethod("OnClosing", flags)!.CreateDelegate<CancelEventHandler>(main);
        main.StateChanged -= typeof(MainWindow).GetMethod("OnWindowStateChanged", flags)!.CreateDelegate<EventHandler>(main);
        main.Show();
        main.UpdateLayout();
        var area = SystemParameters.WorkArea;
        Console.WriteLine($"{main.Title} | work {area} | DPI {VisualTreeHelper.GetDpi(main).PixelsPerInchX} | owner {Box(main)}");
        var web = main.Browser;
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(path,"profile"),
            new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-component-update --disable-sync --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND\""));
        await web.EnsureCoreWebView2Async(env);
        web.CoreWebView2.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        web.CoreWebView2.WebResourceRequested += (_,e) =>
        {
            if (e.Request.Uri.StartsWith("http",StringComparison.OrdinalIgnoreCase))
                e.Response = env.CreateWebResourceResponse(new MemoryStream(),403,"Offline QA","");
        };
        using var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("FOG.WebView2.wwwroot.index.html")!;
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        web.NavigationCompleted += (_,e) => loaded.TrySetResult(e.IsSuccess);
        web.NavigateToString(await new StreamReader(resource).ReadToEndAsync());
        if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10))) throw new InvalidOperationException("Offline WebView unavailable");
        await web.ExecuteScriptAsync("renderPrime({status:'ready',title:'Готово',message:'',gameFilterEnabled:false,gameFilterBusy:false});");
        var adapter = new AdapterView("qa","Ethernet","Ethernet","Подключён","1 Гбит/с",null,["192.0.2.2"],["2001:db8:0:1::253"],["192.0.2.1"],["192.0.2.53","2001:db8::53"],true);
        var pulse = new DiagnosticsWindow(_=>throw new InvalidOperationException("Probes disabled"),()=>"fixture") {Owner=main};
        var network = new NetworkSettingsWindow(()=>[adapter,adapter with { Id="wifi", Name="Wi-Fi" }],_=>{},_=>{},new HomeTests.Fake(),_=>false) {Owner=main};
        network.RefreshAdapters();
        main.Panels.Open(pulse,true);
        main.Panels.Open(network,false);
        var now = DateTimeOffset.UtcNow;
        for (int i=0; i<=60; i++)
            pulse.DisplayTraffic(new TrafficReading(14+6*Math.Sin(i*.24)+5*Math.Abs(Math.Sin(i*2.7)), 3+Math.Sin(i*.62),"Ethernet",now.AddSeconds(i-60),"test"));
        await Task.Delay(750);
        async Task Shot(string name, params Window[] sides)
        {
            await Task.Delay(225);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var windows = new[]{main}.Concat(sides).Where(w=>w.IsVisible && w.WindowState==WindowState.Normal).ToArray();
            foreach (var w in windows) w.UpdateLayout();
            Console.WriteLine(name+" | "+string.Join(" | ",windows.Select(w=>$"{w.GetType().Name} {Box(w)}")));
            var desktop = windows.Select(Box).Aggregate(Rect.Union);
            desktop.Inflate(14,14);
            var scene = new DrawingVisual();
            var data = await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot","{\"format\":\"png\"}");
            using var json = JsonDocument.Parse(data);
            using var bytes = new MemoryStream(json.RootElement.GetProperty("data").GetBytesFromBase64());
            var page = BitmapFrame.Create(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            using (var ctx = scene.RenderOpen())
            {
                ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(37,43,48)),null,new Rect(desktop.Size));
                ctx.PushTransform(new TranslateTransform(-desktop.X,-desktop.Y));
                foreach (var w in windows)
                {
                    var r = Box(w);
                    var dpi = VisualTreeHelper.GetDpi(w);
                    var bmp = new RenderTargetBitmap((int)r.Width,(int)r.Height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                    bmp.Render(w);
                    ctx.DrawImage(bmp,r);
                    if(w==main)
                        ctx.DrawImage(page,new Rect(web.PointToScreen(new Point()),web.PointToScreen(new Point(web.ActualWidth,web.ActualHeight))));
                }
                ctx.Pop();
            }
            var output = new RenderTargetBitmap((int)desktop.Width,(int)desktop.Height,96,96,PixelFormats.Pbgra32);
            output.Render(scene);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(output));
            using var file = File.Create(Path.Combine(path,name+".png"));
            png.Save(file);
        }
        await Shot("together",pulse,network);
        network.Activate();
        network.RecoverConnection.Focus();
        Check(network.RecoverConnection.IsKeyboardFocused && network.RecoverConnection.IsTabStop,
            "DNS check accepts keyboard focus");
        network.RecoverConnection.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        Check(network.ClearDns.IsKeyboardFocused && network.ClearDns.IsTabStop,
            "Tab moves from DNS check to clear without activation");
        var glass=network.ClearDns.Template.FindName("Sheen",network.ClearDns) as Border;
        Check(glass is {IsHitTestVisible:false} && (!SystemParameters.ClientAreaAnimation ||
            SystemParameters.HighContrast || glass.Background is LinearGradientBrush),
            "glass highlight never intercepts input");
        var stopwatch=System.Diagnostics.Stopwatch.StartNew();
        if(glass?.Background is LinearGradientBrush sheen)
        {
            while(stopwatch.ElapsedMilliseconds<900 && sheen.GradientStops.All(s=>s.Offset==2))
                await Task.Delay(16);
            Check(sheen.GradientStops.Any(s=>s.Offset!=2),"glass highlight started on focus");
            while(stopwatch.ElapsedMilliseconds<1800 && sheen.GradientStops.Any(s=>s.Offset!=2))
                await Task.Delay(32);
            Check(sheen.GradientStops.All(s=>s.Offset==2),
                $"glass highlight rests after {stopwatch.ElapsedMilliseconds} ms: "+string.Join(",",sheen.GradientStops.Select(x=>x.Offset)));
        }
        else Check(!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast,"reduced motion is static");
        var dir = Directory.CreateTempSubdirectory("FOG-review-");
        var addresses = new AddressWindow(dir.FullName) {Owner=main};
        var fromPulse=Descendant<AddressButton>(pulse)!.OpenAddresses;
        var fromNetwork=Descendant<AddressButton>(network)!.OpenAddresses;
        var initial=(Box(main),Box(pulse),Box(network));
        Check(initial.Item2.Right+12==initial.Item1.Left && initial.Item1.Right+12==initial.Item3.Left &&
              initial.Item2.Size==initial.Item3.Size && initial.Item2.Top==initial.Item3.Top,"two equal sides, owner clear");
        main.Panels.Addresses(pulse,addresses,fromPulse);
        await Shot("addresses",network,addresses);
        Check(!pulse.IsVisible && Box(addresses)==initial.Item2 && Box(network)==initial.Item3,"left editor keeps all bounds");
        Check(addresses.Host.IsKeyboardFocused,"editor opens on the domain input");
        addresses.Host.Text="draft.test";
        Click(fromNetwork);
        await Task.Delay(150);
        Check(pulse.IsVisible && !network.IsVisible && Box(pulse)==initial.Item2 && Box(addresses)==initial.Item3 &&
              addresses.Host.Text=="draft.test","move editor to right, preserve draft");
        await Shot("right",pulse,addresses);
        main.WindowState=WindowState.Minimized;
        await Task.Delay(130);
        main.WindowState=WindowState.Normal;
        await Task.Delay(175);
        Check(pulse.IsVisible && !network.IsVisible && addresses.IsVisible && addresses.Host.Text=="draft.test" &&
              Box(addresses)==initial.Item3 && Box(pulse)==initial.Item2,"owner minimize retains editor and draft");
        main.WindowState=WindowState.Maximized;
        await Task.Delay(125);
        main.WindowState=WindowState.Normal;
        await Task.Delay(175);
        Check(pulse.IsVisible && !network.IsVisible && addresses.IsVisible && addresses.Host.Text=="draft.test" &&
              Box(addresses)==initial.Item3 && Box(pulse)==initial.Item2,"owner maximize restores editor and draft");
        Press(addresses,Key.Escape);
        await Task.Delay(150);
        Check(!addresses.IsVisible && network.IsVisible && initial==(Box(main),Box(pulse),Box(network)),"Esc restores exact positions");
        Check(fromNetwork.IsKeyboardFocused,"Esc returns focus to opener");
        network.Left+=37;
        network.Top+=17;
        var manual=Box(network);
        var second=new AddressWindow(dir.FullName){Owner=main};
        main.Panels.Addresses(network,second,fromNetwork);
        await Task.Delay(150);
        Check(Box(second)==manual,"right editor at manually moved coordinates");
        Click(second.Back);
        await Task.Delay(150);
        Check(network.IsVisible && !second.IsVisible && Box(network)==manual,"back preserves manual position");
        main.Panels.Open(network,false);
        await Shot("return",pulse,network);
        main.Panels.Open(pulse,true);
        main.Panels.Open(network,false);
        network.Close();
        pulse.Close();
        main.Panels.Open(network,false);
        main.Panels.Open(pulse,true);
        await Shot("reverse",pulse,network);
        Check(initial==(Box(main),Box(pulse),Box(network)),"both opening orders identical");
        async Task Record(string state)
        {
            await Task.Delay(250);
            Console.WriteLine(state+" | "+string.Join(" | ",new Window[]{main,pulse,network}.Select(w=>$"{w.GetType().Name} {(w.IsVisible?w.WindowState:"hidden")} {Box(w)}")));
        }
        main.WindowState=WindowState.Maximized;
        await Record("max");
        Check(!pulse.IsVisible && !network.IsVisible,"maximized main stays clear");
        main.WindowState=WindowState.Normal;
        await Record("restore");
        Check(pulse.IsVisible && network.IsVisible && initial==(Box(main),Box(pulse),Box(network)),"restore both after maximize");
        network.WindowState=WindowState.Minimized;
        main.Left-=50;
        await Record("side-minimized");
        network.WindowState=WindowState.Normal;
        await Record("side-return");
        Check(Box(network).Left==Box(main).Right+12,"minimized side rejoins after movement");
        bool stable=true;
        for(int i=0;i<8;i++)
        {
            main.Left=1260+i*28;
            main.Top=230+i*12;
            await Task.Delay(45);
            stable &= Box(pulse).Right+12==Box(main).Left && Box(network).Left==Box(main).Right+12 &&
                      Box(pulse).Top==Box(network).Top;
        }
        Check(stable,"both sides follow owner through movement");
        main.Left=0;
        await Record("flush-left");
        Check(Box(pulse).Left>=0 && Box(pulse).Right+12==Box(main).Left && Box(network).Left==Box(main).Right+12,"edge does not overlap");
        pulse.Close();
        network.Close();
        await Record("last-closed");

        // Synthetic work area: use the same HWNDs and layout plan; do not change OS display settings.
        var compact = new Rect(359,14,561,701);
        var plan = SideDock.Plan(compact,new Size(1280,728),SideDock.PanelSize,SideDock.PanelSize,true);
        main.Left=plan.MainX;
        main.Top=compact.Top;
        await Task.Delay(225);
        void Place(Window w,Rect r)
        {
            SideDock.FitBody(w,r.Size);
            w.WindowStartupLocation=WindowStartupLocation.Manual;
            w.Left=r.Left; w.Top=r.Top; w.Width=r.Width; w.Height=r.Height;
            w.Show();
        }
        Place(pulse,plan.First);
        Place(network,plan.Second);
        await Shot("compact",pulse,network);
        Check(pulse.ServicesTitle.ActualHeight<32 && pulse.LatencyLabel.ActualHeight<24 &&
            pulse.Chart.ActualHeight>=100,"narrow service labels do not consume the chart");
        Check(network.SettingsTitle.ActualHeight<35 && network.ClearDns.ActualHeight>=26 && network.ClearDns.ActualWidth>=111 && network.RecoverConnection.ActualWidth>=100,
            "network heading and action fit the compact width");
        const string ipv6="2001:0db8:0123:4567:89ab:abcd:9876:abcd";
        adapter=adapter with {IPv6=[ipv6,ipv6],Dns=[ipv6,"192.0.2.53"],Name="USB Ethernet 2.5 Gigabit Network Device"};
        network.RefreshAdapters();
        pulse.DisplayTraffic(new TrafficReading(12345.68,5432.88,adapter.Name,DateTimeOffset.UtcNow,"test"));
        pulse.DisplayRecovery(null,"rolled-back");
        pulse.GatewayState.Text="Пробное правило отменено";
        await Shot("long-values",pulse,network);
        var small = new Rect(plan.First.X,plan.First.Y,342,500);
        Place(pulse,small);
        Place(network,new Rect(plan.Second.Location,small.Size));
        await Shot("minimum",pulse,network);
        Check(pulse.Check.ActualHeight>=30 && pulse.Chart.ActualHeight>=50,"compact chart and check button retain space");
        Check(network.SummaryText().Contains(ipv6),"narrow values keep IPv6 intact in the summary");
        pulse.Hide();
        var narrowEditor = new AddressWindow(dir.FullName) {Owner=main};
        Place(narrowEditor,small);
        await Task.Delay(150);
        for(int i=1;i<=5;i++)
        {
            narrowEditor.Host.Text="long-name-for-domain-preview-"+i+".example.test";
            Press(narrowEditor,Key.Enter);
        }
        Click(narrowEditor.Previous);
        await Shot("addresses-minimum",narrowEditor,network);
        Check(narrowEditor.Items.Children.Count==4 && narrowEditor.Count.Text=="5 / 32","Enter adds domains and all rows return on previous page");
        Check(narrowEditor.Items.ActualHeight>=196 && narrowEditor.Items.TranslatePoint(new Point(0,narrowEditor.Items.ActualHeight),narrowEditor).Y<=
            narrowEditor.Status.TranslatePoint(new Point(),narrowEditor).Y,"editor rows clear of status and pagination");
        narrowEditor.Close();
        main.Panels.Open(pulse,true);
        main.Panels.Open(network,false);
        var closingEditor=new AddressWindow(dir.FullName) {Owner=main};
        main.Panels.Addresses(network,closingEditor,fromNetwork);
        main.Panels.Shutdown();
        Check(!closingEditor.IsVisible && !network.IsVisible,"owner shutdown closes editor without reopening panel");
        network.CloseForOwner();
        pulse.CloseForOwner();
        foreach(var file in dir.GetFiles()) file.Delete();
        dir.Delete();
        web.Dispose();
        main.Close();
        Console.WriteLine($"Dock review: {checks-failures}/{checks} passed");
        if(failures!=0) throw new InvalidOperationException("Dock check failed");
    }
}
