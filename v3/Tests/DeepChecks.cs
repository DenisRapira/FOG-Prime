using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FOG.WebView2;
using FOG.Protocol;

// Wire data only: neither the Agent nor the manual network implementation is started.
static class Ui47
{
    internal static AgentSnapshot Snapshot(DateTimeOffset at,string? gateway=null,string? youtube=null,bool? client=null)
    {
        static ServiceHealth Probe(string name,string? failure) => failure==null
            ? new(name,"ok","ok",1,0,"probe") : new(name,"failed",failure,1,1,"probe");
        var services=new List<ServiceHealth>{Probe("gateway",gateway),Probe("youtube",youtube)};
        if(client is bool ready)services.Add(new("client",ready?"ok":"failed","unknown",1,ready?0:1,"client"));
        string reason=gateway!=null?"gateway":youtube!=null?"youtube":client==false?"client":"ok";
        bool ok=reason=="ok";
        return new AgentSnapshot(ok?"ready":"degraded",true,ok,null,at,
            [new("gateway",gateway==null,412,"fixture"){ GatewayRttMs = gateway==null ? 42 : null },new("www.youtube.com",youtube==null,75,"fixture")],
            GameFilterEnabled:true){Connectivity=new(ok?"healthy":"partial",reason,at,services,"home")};
    }

    internal static RecoveryReport Recovery(string status,bool applied=true,bool committed=false)
    {
        var empty=new RecoveryMetrics(0,0,0,null,null,null,null);
        return new(status,"fixture",applied,committed,null,[],[],empty,empty);
    }
}

static class DeepChecks
{
    static int passed,failed;
    static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static readonly AdapterView Active=new("active","Fixture active","Ethernet","Подключён","1 Гбит/с","DHCP",["192.0.2.2"],["2001:db8:1234:5678:90ab:cdef:1234:5678"],["192.0.2.1"],["2001:db8:1234:5678:90ab:cdef:1234:0053","2001:db8::54"],true);
    static void Check(bool ok,string name){Console.WriteLine((ok?"PASS ":"FAIL ")+name);if(ok)passed++;else failed++;}
    static object? Field(object value,string name)=>value.GetType().GetField(name,Private)!.GetValue(value);
    static T Element<T>(Window w,string name)=>(T)w.FindName(name);
    static async Task Wait(Func<bool> done)
    {var start=DateTime.UtcNow;while(!done()){if(DateTime.UtcNow-start>TimeSpan.FromSeconds(4))throw new TimeoutException("Fixture operation");await Task.Delay(5);}}
    [STAThread] public static int RunSuite()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(90)};
        timer.Tick+=(_,_)=>{Console.Error.WriteLine("TIMEOUT");app.Shutdown(2);};timer.Start();
        app.Dispatcher.BeginInvoke(async ()=>
        {
            try
            {
                foreach(var scenario in new[]{"healthy","repair","decline-clear","partial","change","double","clear-error","protected","ambiguous","rights","cancel","unknown","dns-change","proxy-change","check-change","check-double","cancel-consent"})
                    await Recover(scenario);
                await NativeWindows();
                await Pulse47();
                await Docks();
                Traffic();
                await Sleep();
                await Updates();
                await Stop();
            }
            catch(Exception e){Console.Error.WriteLine(e);failed++;}
            finally{timer.Stop();Console.WriteLine($"TOTAL pass={passed} fail={failed}");app.Shutdown(failed==0?0:1);}
        });
        return app.Run();
    }
    static async Task Docks()
    {
        var panelSize=SideDock.PanelSize;
        foreach(var scale in new[]{1.0,1.25,1.5,1.75,2.0})
        foreach(var width in new[]{1280,1366,1536,1920,2560,3440})
        {
            var area=new Size(width/scale,(width<1600?728:1040)/scale);
            var bounds=new Rect(area);
            bool safe=true;
            foreach(var preferred in new[]{460d,561d,680d})
            {
                var mainWidth=SideDock.FitWidth(preferred,460,area.Width,2);
                safe &= mainWidth<=preferred && mainWidth>=460 && SideDock.FitWidth(preferred,460,area.Width,0)==preferred;
                if(area.Width>=1168) safe &= area.Width-mainWidth>=708;
                foreach(var x in new[]{0,(area.Width-mainWidth)/2,area.Width-mainWidth})
                foreach(var left in new[]{true,false})
                {
                    var result=SideDock.Plan(new Rect(x,20,mainWidth,701),area,panelSize,panelSize,left);
                    var center=new Rect(result.MainX,20,mainWidth,701);
                    safe &= bounds.Contains(result.First) && !center.IntersectsWith(result.First);
                    if(!result.Second.IsEmpty) safe &= bounds.Contains(result.Second) && !result.Second.IntersectsWith(center) &&
                        !result.First.IntersectsWith(result.Second) && (result.First.X<center.X)==left;
                    if(area.Width-mainWidth>=708) safe &= !result.Second.IsEmpty &&
                        result.First.Height==result.Second.Height && result.First.Top==result.Second.Top;
                }
            }
            Check(safe,$"dock bounds {width} px at {scale*100}%");
        }
        var main=new Window{Width=561,Height=701,WindowStartupLocation=WindowStartupLocation.CenterScreen,WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        main.Show();
        var dock=new SideDock(main);
        var pulse=new DiagnosticsWindow(_=>throw new Exception(),()=>"fixture"){Owner=main,ShowActivated=false,Opacity=0};
        var settings=new NetworkSettingsWindow(()=>[Active],_=>{},_=>{},new Platform(),_=>false){Owner=main,ShowActivated=false,Opacity=0};
        var temp=Directory.CreateTempSubdirectory("FOG-dock-");
        try
        {
            settings.RefreshAdapters();
            static Rect Bounds(Window w)=>new Rect(w.Left,w.Top,w.ActualWidth,w.ActualHeight);
            bool Safe(Window a)=>a.IsVisible && !Bounds(a).IntersectsWith(Bounds(main));
            foreach(var left in new[]{true,false})
            {
                Window a=left?pulse:settings,b=left?settings:pulse;
                dock.Open(b,!left);
                dock.Open(a,left);
                await Task.Delay(150);
                Check(Safe(a) && (!b.IsVisible || Safe(b)&&!Bounds(a).IntersectsWith(Bounds(b))),"native side placement "+left);
                var edit=new AddressWindow(temp.FullName){Owner=main,ShowActivated=false,Opacity=0};
                dock.Addresses(a,edit);
                await Task.Delay(150);
                Check(Safe(edit)&&!a.IsVisible,"addresses replace source "+left);
                edit.Close();
                await Task.Delay(150);
                Check(Safe(a)&&!edit.IsVisible,"addresses return to source "+left);
                a.Hide();b.Hide();
            }
        }
        finally{dock.Shutdown();pulse.CloseForOwner();settings.CloseForOwner();main.Close();temp.Delete();}
    }
    static async Task Recover(string scenario)
    {
        var fake=new Platform{Healthy=scenario=="healthy",Safe=scenario!="protected",NoRights=scenario=="rights",ClearError=scenario=="clear-error",Unknown=scenario=="unknown"};
        bool check=scenario is "healthy" or "partial" or "unknown" or "check-double" or "check-change";
        var prompts=new List<string>();var inactive=Active with{Id="inactive",Primary=false};
        NetworkSettingsWindow? window=null;
        window=new NetworkSettingsWindow(()=>scenario=="ambiguous"?[Active,Active with{Id="second"}]:[inactive,Active],_=>throw new Exception("Unexpected clipboard"),_=>throw new Exception("Unexpected launch"),fake,message=>
        {
            prompts.Add(message);
            if(scenario=="change")fake.Attachment="changed";
            if(scenario=="proxy-change")fake.Safe=false;
            if(scenario=="dns-change")fake.Dns="192.0.2.9";
            if(scenario=="cancel-consent")window!.Close();
            return scenario!="decline-clear";
        }){Left=-16000,Top=-16000,ShowInTaskbar=false};
        try
        {
            window.Show();window.RefreshAdapters();window.Adapters.SelectedItem=inactive;
            Check(fake.Resolves==0&&fake.Clears==0,"opening settings has no probes: "+scenario);
            var button=check?window.RecoverConnection:window.ClearDns;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(scenario is "double" or "check-double")button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(scenario=="cancel")window.Close();
            if(scenario=="check-change")fake.Switch=true;
            await Wait(()=>Field(window,"_recoveryRun") is null);
            var text=window.RecoveryStatus.Text;
            bool clear=scenario is "repair" or "double" or "clear-error";
            Check(fake.Clears==(clear?1:0) && fake.Resolves==(check?2:0),"single isolated action: "+scenario);
            Check(fake.AdapterIds.All(x=>x==Active.Id),"active adapter independent of tab: "+scenario);
            if(scenario is "repair" or "double")Check(prompts.Count==1&&text.Contains("очищен"),"manual clear confirmed once");
            if(check)Check(prompts.Count==0 && (scenario=="check-change"?text.Contains("изменилась"):text.Contains("Discord")&&text.Contains("YouTube")),"DNS only: "+scenario);
            if(scenario=="unknown")Check(text.Contains("нет ответа"),"no false DNS success");
            if(scenario is "protected" or "ambiguous" or "rights")Check(prompts.Count==0,"unsafe context blocked: "+scenario);
            if(scenario is "change" or "dns-change" or "proxy-change")Check(text.Contains("изменилась"),"changed context blocks clear");
            if(scenario=="clear-error")Check(text.Contains("неизвестен"),"unknown outcome never retried");
            if(scenario is "cancel" or "cancel-consent" or "decline-clear")Check(text.Contains("отменена"),"cancel: "+scenario);
            if(prompts.Count>0)Check(prompts.Single().Contains("все приложения")&&prompts.Single().Contains("один раз"),"consent global scope");
            Check(button.IsEnabled&&window.ClearDns.IsEnabled&&window.RecoverConnection.IsEnabled,"actions restored: "+scenario);
        }
        finally{window.CloseForOwner();}
    }
    static IEnumerable<DependencyObject> Desc(DependencyObject root)
    {for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var c=VisualTreeHelper.GetChild(root,i);yield return c;foreach(var n in Desc(c))yield return n;}}
    static async Task NativeWindows()
    {
        int checks=0;string? copied=null;string? launched=null;
        var pending=new TaskCompletionSource<ManualNetworkResult>();
        var pulse=new DiagnosticsWindow(async token=>{checks++;return await pending.Task.WaitAsync(token);},()=>"fixture");
        var adapters=Enumerable.Range(0,7).Select(i=>Active with{Id="adapter-"+i,Name="Fixture "+i,Primary=i==0}).ToArray();
        var settings=new NetworkSettingsWindow(()=>adapters,value=>copied=value,value=>launched=value,new Platform(),_=>false);
        var owner=new Window{Left=-16000,Top=-16000,Width=100,Height=80,ShowInTaskbar=false};owner.Show();
        pulse.Owner=owner;settings.Owner=owner;
        foreach(var w in new Window[]{pulse,settings}){w.Left=-16000;w.Top=-16000;w.ShowInTaskbar=false;w.Height=480;}
        try
        {
            for(int i=0;i<10;i++)
            {
                if(i%2==0){pulse.Show();settings.Show();}else{settings.Show();pulse.Show();}
                settings.RefreshAdapters();pulse.UpdateLayout();settings.UpdateLayout();
                Check(pulse.IsVisible&&settings.IsVisible,"two windows coexist cycle "+i);
                var button=Element<Button>(pulse,"Check");button.ApplyTemplate();
                var arrow=(System.Windows.Shapes.Path)button.Template.FindName("ActionArrow",button);
                var frozen=new TranslateTransform();frozen.Freeze();arrow.RenderTransform=frozen;
                foreach(var routed in new[]{Mouse.MouseEnterEvent,Mouse.MouseLeaveEvent})button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=routed});
                Check(!arrow.RenderTransform.IsFrozen,"hover clones frozen transform cycle "+i);
                pulse.WindowState=WindowState.Minimized;pulse.WindowState=WindowState.Normal;
                settings.WindowState=WindowState.Minimized;settings.WindowState=WindowState.Normal;
                pulse.Close();settings.Close();Check(owner.IsVisible&&!pulse.IsVisible&&!settings.IsVisible,"close hides only auxiliaries "+i);
            }
            settings.Show();settings.RefreshAdapters();
            for(int i=0;i<2;i++)Element<Button>(settings,"NextAdapters").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Element<ListBox>(settings,"Adapters").Items.Count==1&&!Element<Button>(settings,"NextAdapters").IsEnabled,"adapter paging bounded at seven");
            for(int i=0;i<2;i++)Element<Button>(settings,"PreviousAdapters").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!Element<Button>(settings,"PreviousAdapters").IsEnabled,"paging returns first page");
            foreach(var label in new[]{"IPv6","DNS"})
            {
                var button=Desc(settings).OfType<Button>().Single(x=>AutomationProperties.GetName(x)=="Скопировать: "+label);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copied==AdapterView.Addresses(label=="DNS"?Active.Dns:Active.IPv6),"full untruncated "+label+" clipboard payload");
            }
            typeof(NetworkSettingsWindow).GetMethod("CopySummary",Private)!.Invoke(settings,[settings,new RoutedEventArgs()]);
            Check(copied==settings.SummaryText(),"summary uses complete values");
            typeof(NetworkSettingsWindow).GetMethod("OpenWindows",Private)!.Invoke(settings,[settings,new RoutedEventArgs()]);
            Check(launched=="ms-settings:network-ethernet","settings link is fixed Windows URI");
            pulse.Show();var check=Element<Button>(pulse,"Check");check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(checks==1&&!check.IsEnabled,"manual service check double click serialized");
            pulse.DisplayTraffic(new(0,0,"Fixture",DateTimeOffset.UtcNow,"first"));
            pulse.DisplayTraffic(new(null,null,"Fixture",null,"second"));
            pending.TrySetResult(new(new(true,42,DateTimeOffset.UtcNow),new(false,5000,DateTimeOffset.UtcNow)));
            await Wait(()=>check.IsEnabled);
            Check(Element<TextBlock>(pulse,"Latency").Text=="Не измерено","changed network discards in-flight check");
            Check(!Desc(settings).Concat(Desc(pulse)).OfType<ScrollViewer>().Any(x=>x.ScrollableHeight>.5||x.ScrollableWidth>.5),"compact 480DIP no scroll extent");
        }
        finally{pulse.CloseForOwner();settings.CloseForOwner();owner.Close();}
    }
    static async Task Pulse47()
    {
        int calls=0;
        var pending=new TaskCompletionSource<ManualNetworkResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pulse=new DiagnosticsWindow(token=>{calls++;return pending.Task.WaitAsync(token);},()=>"fixture"){
            Left=-16000,Top=-16000,ShowInTaskbar=false,ShowActivated=false};
        try
        {
            pulse.Show();
            var now=DateTimeOffset.UtcNow;
            pulse.DisplayTraffic(new(0,0,"Fixture",now,"fixture"));
            var legacy=Ui47.Snapshot(now) with{Connectivity=null};
            var limited=Ui47.Snapshot(now.AddSeconds(-90),youtube:"rate-limit") with{UpdatedAt=now};
            pulse.DisplaySnapshot(legacy);
            Check(pulse.GatewayState.Text=="Нет свежих данных" && pulse.YouTubeState.Text=="Нет свежих данных" &&
                pulse.Latency.Text=="Не измерено","Pulse .46 probes without measurement time are not live");
            pulse.DisplaySnapshot(limited with { Probes = [new("gateway",true,412,"old-probe")] });
            Check(pulse.Latency.Text=="Не измерено" && pulse.LatencyUnit.Text=="" && pulse.GatewayState.Text=="Отвечает",
                "a successful legacy probe has no measured RTT and cannot display handshake duration");
            pulse.DisplaySnapshot(limited);
            Check(pulse.LatencyLabel.Text=="Пинг Gateway" && pulse.LatencyLabel.ToolTip.ToString()!.Contains("голос"),
                "Gateway RTT is distinct from voice ping");
            Check(pulse.GatewayState.Text=="Отвечает" && pulse.GatewayAge.Text.Contains("HELLO/ACK") &&
                pulse.GatewayAge.Text.Contains("1 мин") && pulse.Latency.Text=="42" && pulse.LatencyUnit.Text=="мс" &&
                pulse.Evidence.Text.Contains("Клиент не подтверждён"),"Pulse ACK with no journal is not READY");
            Check(pulse.YouTubeState.Text=="Пауза сервиса" && pulse.YouTubeEvidence.Text.Contains("HTTPS 204") &&
                pulse.Evidence.Text.Contains("Повторите позже"),"Pulse rate limit is not a transport outage or playback confirmation");
            var failed=Ui47.Snapshot(now.AddSeconds(-10),gateway:"tls-rejected");
            pulse.DisplaySnapshot(failed);
            Check(pulse.GatewayState.Text=="TLS отклонён" && pulse.YouTubeState.Text=="Отвечает" &&
                pulse.Latency.Text=="Не измерено" && pulse.LatencyUnit.Text=="" &&
                pulse.Evidence.Text.Contains("дату и время"),"Pulse failing Gateway clears latency without losing YouTube");
            pulse.DisplaySnapshot(Ui47.Snapshot(now,client:false));
            Check(pulse.GatewayState.Text=="Отвечает" && pulse.Evidence.Text.Contains("Клиент сообщил об ошибке"),
                "Pulse successful ACK does not mask a client error");
            pulse.DisplaySnapshot(Ui47.Snapshot(now,client:true));
            Check(pulse.Evidence.Text.Contains("Получен READY клиента") &&
                !pulse.Evidence.Text.Contains("после проверки"),"client READY without a trial is not recovery");
            foreach(var seconds in new[]{-180,60})
            {
                var invalid=Ui47.Snapshot(now.AddSeconds(seconds),client:true) with{UpdatedAt=now};
                pulse.DisplaySnapshot(invalid);
                Check(pulse.GatewayState.Text=="Данные устарели" && pulse.YouTubeState.Text=="Данные устарели" &&
                    pulse.Latency.Text=="Не измерено" && pulse.LatencyUnit.Text=="" &&
                    !pulse.Evidence.Text.Contains("READY"),"Pulse rejects stale or future batch despite new envelope: "+seconds);
                bool rejected=false;
                try{ManualNetworkCheck.FromSnapshot(invalid);}catch(InvalidDataException){rejected=true;}
                Check(rejected,"manual conversion rejects out-of-window measurements: "+seconds);
            }
            await PulseOutcomes(pulse,limited,legacy,now);
            Check(calls==0,"opening Pulse, rendering snapshots and resizing never run a check");
            async Task ClickTwice(ManualNetworkResult result,int expected)
            {
                for(int i=0;i<2;i++)pulse.Check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                pulse.DisplaySnapshot(limited);
                Check(calls==expected && !pulse.Check.IsEnabled && pulse.GatewayState.Text=="Проверяем…" &&
                    pulse.YouTubeState.Text=="Проверяем…","Pulse repeated click and refresh share one check #"+expected);
                pending.SetResult(result);
                await Wait(()=>pulse.Check.IsEnabled);
                Check(calls==expected && pulse.Check.Content is "Проверить сеть","Pulse rearms once after check #"+expected);
                pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            var manual=Ui47.Snapshot(now.AddSeconds(-20),youtube:"server");
            await ClickTwice(ManualNetworkCheck.FromSnapshot(manual),1);
            pulse.DisplaySnapshot(limited);
            Check(pulse.GatewayState.Text=="Отвечает" && pulse.YouTubeState.Text=="Ошибка сервера" &&
                pulse.Evidence.Text.Contains("Клиент не подтверждён") && pulse.Latency.Text=="42",
                "older automatic data cannot displace the manual result");
            var okColor=((SolidColorBrush)pulse.GatewayState.Foreground).Color;
            var failureColor=((SolidColorBrush)pulse.YouTubeState.Foreground).Color;
            pulse.DisplaySnapshot(failed);
            Check(pulse.GatewayState.Text=="TLS отклонён" && pulse.YouTubeState.Text=="Отвечает" &&
                pulse.Latency.Text=="Не измерено","newer automatic batch supersedes manual result");
            Check(okColor==Color.FromRgb(167,239,133) && failureColor==Color.FromRgb(241,196,130) &&
                ((SolidColorBrush)pulse.GatewayState.Foreground).Color==failureColor &&
                ((SolidColorBrush)pulse.YouTubeState.Foreground).Color==okColor,
                "automatic failure and success swap the .46 manual status colors");
            // A trial may finish without another probe batch. Its warning has an independent timestamp.
            var repeated=Ui47.Snapshot(now.AddSeconds(-5),youtube:"server");
            await ClickTwice(ManualNetworkCheck.FromSnapshot(repeated),2);
            pulse.DisplaySnapshot(repeated with{LastRecovery=Ui47.Recovery("rollback-unconfirmed"),LastRecoveryAt=now});
            Check(pulse.YouTubeState.Text=="Ошибка сервера" && (pulse.Evidence.Text.Contains("Откат не подтверждён") ||
                pulse.BatchDetails.Visibility==Visibility.Visible && pulse.BatchDetails.Text.Contains("Откат не подтверждён")),
                "manual result cannot hide a new unconfirmed rollback from the same probe batch");
            await ClickTwice(new(new(true,437,now) { GatewayRttMs=37 },new(true,50,now)),3);
            Check(pulse.Latency.Text=="37" && pulse.Evidence.Text.Contains("не подтверждают вход") &&
                pulse.Evidence.Text.Contains("голос"),"manual ACK alone confirms neither login nor voice");
            pulse.DisplaySnapshot(limited with{LastRecovery=Ui47.Recovery("client-ready",committed:true),
                LastRecoveryAt=now.AddMinutes(2)});
            Check(pulse.Latency.Text=="37" && pulse.YouTubeState.Text=="Отвечает" &&
                pulse.GatewayState.Text=="Отвечает" && !pulse.Evidence.Text.Contains("подключился"),
                "future recovery timestamp cannot displace a newer manual measurement with an older batch");
            pulse.Check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pending.SetException(new InvalidOperationException("fixture"));
            await Wait(()=>pulse.Check.IsEnabled);
            pulse.DisplaySnapshot(limited);
            Check(pulse.Evidence.Text=="Не удалось завершить проверку." &&
                pulse.GatewayState.Text=="Нет свежих данных" && pulse.Latency.Text=="Не измерено",
                "failed recheck cannot replay an older successful snapshot");
            await Task.Delay(20);
            pulse.DisplaySnapshot(Ui47.Snapshot(DateTimeOffset.UtcNow));
            Check(pulse.Evidence.Text!="Не удалось завершить проверку.","fresh automatic evidence replaces manual error");
        }
        finally{pulse.CloseForOwner();}
    }

    static async Task PulseOutcomes(DiagnosticsWindow pulse,AgentSnapshot limited,AgentSnapshot legacy,DateTimeOffset now)
    {
        const string connected="Клиент подключился после проверки.";
        var success=Ui47.Recovery("client-ready",committed:true);
        var confirmed=limited with{LastRecovery=success,LastRecoveryAt=now.AddSeconds(-5)};
        bool Details(string text)=>pulse.BatchDetails.Visibility==Visibility.Visible && pulse.BatchDetails.Text.Contains(text);
        pulse.DisplaySnapshot(confirmed);
        Check(pulse.GatewayState.Text=="Клиент подключён" && pulse.GatewayAge.Text.Contains("Новый READY") &&
            pulse.Evidence.Text==connected && Details(connected) && pulse.YouTubeState.Text=="Пауза сервиса",
            "Pulse newer committed client READY preserves the independent YouTube failure");
        await PulseBounds(pulse);
        pulse.DisplaySnapshot(legacy);
        Check(pulse.GatewayState.Text=="Нет свежих данных" && pulse.Latency.Text=="Не измерено" &&
            pulse.LatencyUnit.Text=="" && !pulse.Evidence.Text.Contains(connected) && !Details(connected),
            "Pulse .47 -> .46 drops previous READY, action and latency");
        foreach(var invalid in new[]{
            confirmed with{LastRecovery=success with{Applied=false}},
            confirmed with{LastRecovery=success with{Committed=false}},
            confirmed with{LastRecovery=success with{Status="gateway-confirmed"}},
            confirmed with{LastRecoveryAt=null},confirmed with{LastRecoveryAt=now.AddSeconds(60)},
            confirmed with{LastRecoveryAt=now.AddMinutes(-4)}})
        {
            pulse.DisplaySnapshot(invalid);
            Check(pulse.GatewayState.Text=="Отвечает" && !Details(connected) &&
                pulse.Evidence.Text.Contains("Клиент не подтверждён"),
                $"Pulse no false READY: {invalid.LastRecovery!.Status} applied={invalid.LastRecovery.Applied} committed={invalid.LastRecovery.Committed} age={now-invalid.LastRecoveryAt}");
        }
        pulse.DisplaySnapshot(confirmed with{LastRecoveryAt=now.AddSeconds(-110)});
        Check(Details(connected) && pulse.GatewayState.Text=="Отвечает" && pulse.GatewayAge.Text.Contains("HELLO/ACK"),
            "older client READY remains history, not the current Gateway state");
        foreach(var (status,caption) in new[]{("rolled-back","Пробное правило отменено"),
            ("revoked","Пробное правило отменено"),("rollback-unconfirmed","Откат не подтверждён")})
        {
            pulse.DisplaySnapshot(confirmed);
            pulse.DisplaySnapshot(confirmed with{LastRecovery=Ui47.Recovery(status),
                LastRecoveryAt=status=="rollback-unconfirmed"?now.AddMinutes(-5):now});
            Check(Details(caption) && !Details(connected) && pulse.GatewayState.Text=="Отвечает" &&
                !pulse.Evidence.Text.Contains(connected) && (status!="rollback-unconfirmed" || Details("приостановлены")),
                "Pulse rollback displaces success; unconfirmed rollback outlives freshness: "+status);
        }
    }

    static async Task PulseBounds(DiagnosticsWindow pulse)
    {
        Rect Box(FrameworkElement e)=>e.TransformToAncestor(pulse).TransformBounds(new Rect(e.RenderSize));
        foreach(var size in new[]{SideDock.PanelSize,new Size(347,604),new Size(342,500),new Size(342,480)})
        {
            pulse.Width=size.Width;pulse.Height=size.Height;
            SideDock.FitBody(pulse,size);
            await pulse.Dispatcher.InvokeAsync(pulse.UpdateLayout,DispatcherPriority.Loaded);
            var viewport=new Rect(-1,-1,pulse.ActualWidth+2,pulse.ActualHeight+2);
            var boxes=new[]{Box(pulse.Chart),Box(pulse.GatewayState),Box(pulse.LatencyRow),Box(pulse.YouTubeState),Box(pulse.Check)};
            Check(Math.Abs(pulse.ActualWidth-size.Width)<=1 && Math.Abs(pulse.ActualHeight-size.Height)<=1 &&
                boxes.All(r=>r.Width>0 && r.Height>0 && viewport.Contains(r)) &&
                boxes.Zip(boxes.Skip(1),(a,b)=>a.Bottom<=b.Top+1).All(fits=>fits) &&
                Box(pulse.LatencyLabel).Right<=Box(pulse.LatencyRow).Left+1,
                $"Pulse client READY: chart, service rows and action fit {size.Width}x{size.Height}, actual {pulse.ActualWidth}x{pulse.ActualHeight}");
        }
    }

    sealed class Clock:TimeProvider
    {internal long Value;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>Value;public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddMilliseconds(Value);internal void Advance(double seconds)=>Value+=(long)(seconds*1000);}
    static void Traffic()
    {
        var clock=new Clock();InterfaceCounters? counters=new("a","Fixture",1000000,2000000);int reads=0;
        var monitor=new PassiveTrafficMonitor(()=>{reads++;return counters;},clock);
        Check(monitor.Sample().DownloadMbps is null,"first traffic reading unknown");clock.Advance(2);Check(monitor.Sample().DownloadMbps==0,"real idle zero");
        counters=counters with{Received=3000000};clock.Advance(2);Check(monitor.Sample().DownloadMbps==8,"counter rate calculation");
        monitor.SetPaused(true);int count=reads;clock.Advance(20);Check(monitor.Sample().DownloadMbps is null&&reads==count,"hidden collector performs no reads");
        monitor.SetPaused(false);Check(monitor.Sample().DownloadMbps is null,"resume resets baseline");
        clock.Advance(2);Check(monitor.Sample().DownloadMbps==0,"resume reacquires baseline");
        counters=counters with{Id="b"};clock.Advance(2);Check(monitor.Sample().DownloadMbps is null,"adapter change no fake spike");
        counters=counters with{Received=1};clock.Advance(2);Check(monitor.Sample().DownloadMbps is null,"counter reset no fake speed");
        clock.Advance(20);Check(monitor.Sample().DownloadMbps is null,"long gap no stale average");
        var chart=new TrafficChart();var t=DateTimeOffset.UtcNow;
        chart.Present(new(5000,2,"fixture",t,"a"),t);Check(chart.CeilingMbps>=5000,"chart accommodates 5Gbps");
        chart.Present(new(1,2,"fixture",t.AddSeconds(61),"a"),t.AddSeconds(61));Check(chart.CeilingMbps<5000,"60sec peak expires");
        chart.SetWindow(300);Check(chart.CeilingMbps>=5000,"5min window includes earlier peak");
        chart.SetLines(false,true);Check(chart.CeilingMbps<100,"hidden receive peak ignored");
        for(int i=0;i<400;i++)chart.Present(new(null,null,"fixture",null,"a"),t.AddSeconds(62+i));
        Check(((System.Collections.ICollection)Field(chart,"_samples")!).Count<=320,"chart history bounded");
    }
    static async Task Sleep()
    {
        int suspends=0,resumes=0;var pending=new TaskCompletionSource<bool>();
        using var controller=new BrowserSleepController(()=>{suspends++;return pending.Task;},()=>resumes++);
        var first=controller.SetMinimizedAsync(true);var same=controller.SetMinimizedAsync(true);
        Check(ReferenceEquals(first,same)&&suspends==1,"sleep requests coalesce");
        var restore=controller.SetMinimizedAsync(false);Check(resumes==1&&!controller.WantsSleep,"restore immediate during pending suspend");
        pending.SetResult(true);await Task.WhenAll(first,restore);Check(resumes==2,"late suspend is resumed");
        controller.Dispose();await controller.SetMinimizedAsync(true);Check(suspends==1,"disposed browser is not touched");
    }
    sealed class Handler(string json,HttpStatusCode status=HttpStatusCode.OK):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){token.ThrowIfCancellationRequested();if(request.RequestUri!.Host!="api.github.com")throw new Exception("Unexpected endpoint");return Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(json)});}}
    static async Task Updates()
    {
        foreach(var uri in new[]{"http://github.com/DenisRapira/FOG-Prime/releases/tag/v3","https://github.com.evil.test/DenisRapira/FOG-Prime/releases/tag/v3","https://github.com:444/DenisRapira/FOG-Prime/releases/tag/v3","https://x@github.com/DenisRapira/FOG-Prime/releases/tag/v3","https://github.com/other/repo/releases/tag/v3"})
            Check(!UpdateChecker.IsTrustedReleaseUri(new Uri(uri)),"untrusted update URI rejected: "+uri);
        foreach(var flag in new[]{"stable","draft","prerelease","untrusted","old"})
        {
            var json=System.Text.Json.JsonSerializer.Serialize(new{tag_name=flag=="old"?"v2.0.2":"v3.0.1",html_url=flag=="untrusted"?"https://evil.test/release":"https://github.com/DenisRapira/FOG-Prime/releases/tag/v3.0.1",draft=flag=="draft",prerelease=flag=="prerelease"});
            using var checker=new UpdateChecker(new Handler(json));var result=await checker.CheckAsync("3.0.0",default);
            Check((result is not null)==(flag=="stable"),"update response policy: "+flag);
        }
        using(var checker=new UpdateChecker(new Handler(new string('x',131073))))
        {try{await checker.CheckAsync("2.0.3",default);Check(false,"oversized update response");}catch(InvalidDataException){Check(true,"oversized update response rejected");}}
        using(var checker=new UpdateChecker(new Handler("{}",HttpStatusCode.TooManyRequests)))
        {try{await checker.CheckAsync("2.0.3",default);Check(false,"update HTTP failure");}catch(HttpRequestException){Check(true,"update HTTP failure not presented as update");}}
    }
    static async Task Stop()
    {
        foreach(var scenario in new[]{"ok","failed","missing","running","throws"})
        {
            var main=new MainWindow();int count=0;
            typeof(MainWindow).GetField("_autoStartRequested",Private)!.SetValue(main,true);
            await main.StopNetworkModeAsync((cmd,token)=>
            {
                count++;if(scenario=="throws")throw new IOException("Fixture");
                return Task.FromResult(new AgentResponse(scenario!="failed","",null,null,scenario=="missing"?null:new AgentSnapshot(scenario=="running"?"ready":"stopped",scenario=="running",false,null,DateTimeOffset.UtcNow,[])));
            });
            Check(count==1&&!(bool)Field(main,"_autoStartRequested")!,"stop disables automatic restart: "+scenario);
            Check(Field(main,"_modePaused") is bool paused && paused == (scenario=="ok"),"stop requires confirmed stopped Engine: "+scenario);
            Check(!(bool)Field(main,"_shutdownInProgress")!,"stop never closes app: "+scenario);
            ((UpdateChecker)Field(main,"_updateChecker")!).Dispose();
        }
    }
    sealed class Platform:IRecoveryPlatform
    {
        public bool SupportsDnsChanges=>false;
        internal bool Healthy,Safe=true,NoRights,ClearError,Unknown,Benefit=true,ChangeAfterClear;
        internal bool Switch; internal string Dns="192.0.2.1";
        internal int Resolves,Clears,PostResolves;internal string Attachment="fixture";internal List<string> AdapterIds=[];
        public Task<RecoverySnapshot> CaptureAsync(AdapterView adapter,CancellationToken token){token.ThrowIfCancellationRequested();if(NoRights)throw new UnauthorizedAccessException("Fixture");AdapterIds.Add(adapter.Id);return Task.FromResult(new RecoverySnapshot(adapter.Id,Attachment,Safe,Safe?"":"VPN",new(DnsMode.Unknown,[Dns],DnsMode.Unknown,[])));}
        public async Task<DnsObservation> ResolveAsync(bool comparison,CancellationToken token){Resolves++;if(Clears>0)PostResolves++;await Task.Delay(1,token);if(Switch)Attachment="new";return new(comparison||Healthy?DnsAnswer.Ok:Unknown?DnsAnswer.Timeout:DnsAnswer.NameError,["192.0.2.10"]);}
        public Task<AddressObservation> CheckAddressAsync(DnsObservation dns,bool comparison,CancellationToken token){token.ThrowIfCancellationRequested();return Task.FromResult(new AddressObservation(dns.Answer==DnsAnswer.Ok));}
        public Task ClearCacheAsync(RecoverySnapshot snapshot,CancellationToken token){token.ThrowIfCancellationRequested();Clears++;if(ClearError)throw new IOException("Fixture unknown");Healthy=Benefit;if(ChangeAfterClear)Attachment="new-network";return Task.CompletedTask;}
        public Task SaveOriginalAsync(RecoverySnapshot s,CancellationToken t)=>throw new Exception("Forbidden backup");
        public Task ApplyDnsAsync(RecoverySnapshot s,CancellationToken t)=>throw new Exception("Forbidden DNS mutation");
        public Task RestoreDnsAsync(RecoverySnapshot s,CancellationToken t)=>throw new Exception("Forbidden DNS restore");
    }
}
