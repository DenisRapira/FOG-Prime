using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FOG.WebView2;
using FOG.Protocol;
using System.Reflection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
class HomeTests {
 static int pass, fail;
 static void Check(bool v,string n){if(v){Console.WriteLine("PASS "+n);pass++;}else{Console.WriteLine("FAIL "+n);fail++;}}
 [STAThread] public static int RunSuite(string[] args) {
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(45)};timer.Tick+=(_,_)=>{Console.Error.WriteLine("TIMEOUT");app.Shutdown(2);};timer.Start();
  app.Dispatcher.BeginInvoke(async ()=>{try {await Run(args[0]);}catch(Exception e){Console.Error.WriteLine(e);fail++;}finally{timer.Stop();Console.WriteLine($"TOTAL pass={pass} fail={fail}");app.Shutdown(fail==0?0:1);}});
  return app.Run();
 }
 static readonly AdapterView Adapter=new("qa","Ethernet QA","Ethernet","Подключён","1 Гбит/с",null,["192.0.2.2"],[],["192.0.2.1"],["192.0.2.53"],true);
 static async Task Run(string path) {
  var main=new MainWindow();
  Check(main.Title.Contains("3.0.0"),"exact candidate identity");
  var fields=BindingFlags.Instance|BindingFlags.NonPublic;
  var type=typeof(MainWindow);
  type.GetField("_autoStartRequested",fields)!.SetValue(main,true);
  int stops=0;
  async Task<AgentResponse> StopFake(string cmd,CancellationToken _) {
    Check(cmd=="stop","native handler sent only the existing Agent stop");
    stops++; await Task.Delay(20);
    return new AgentResponse(true,"stopped","fake success",null,new AgentSnapshot("stopped",false,false,null,DateTimeOffset.UtcNow,[]));
  }
  await Task.WhenAll(main.StopNetworkModeAsync(StopFake),main.StopNetworkModeAsync(StopFake));
  Check(stops==1&&!(bool)type.GetField("_shutdownInProgress",fields)!.GetValue(main)!&&!(bool)type.GetField("_autoStartRequested",fields)!.GetValue(main)!,"double click uses one stop, leaves window lifecycle and auto mode off");

  var pulse=new DiagnosticsWindow(_=>throw new InvalidOperationException("No live probes"),()=>"fixture");
  var settings=new NetworkSettingsWindow(()=>[Adapter],_=>{},_=>{},new Fake(),_=>false);
  foreach(var w in new Window[]{pulse,settings}) {w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-16000;w.Top=-16000;w.Height=500;}
  settings.RefreshAdapters();
  for(int i=0;i<6;i++) {pulse.Show();settings.Show();pulse.UpdateLayout();settings.UpdateLayout();pulse.Hide();settings.Hide();}
  Check(!pulse.IsVisible&&!settings.IsVisible,"six native two-window layout and reopen cycles");
  Check(pulse.FindName("Chart") is TrafficChart && settings.FindName("RecoverConnection") is Button,"real chart and recovery controls");
  static void Capture(Window w,string file,int dpi=96){
    w.Show();w.UpdateLayout();
    var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w.ActualWidth*dpi/96),(int)(w.ActualHeight*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
    bmp.Render(w);var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
    using var stream=File.Create(file);png.Save(stream);
  }
  var folder=Directory.CreateTempSubdirectory("FOG45-");
  var editor=new AddressWindow(folder.FullName){WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000};
  try {
    editor.Show();editor.UpdateLayout();
    void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    void Add(string name){editor.Host.Text=name;Click(editor.Add);}
    Add("https://bad.test");
    Check(editor.Count.Text=="0 / 32","reject URL in domain window");
    foreach(var item in new[]{"ALPHA.TEST","alpha.test","beta.test","cdn.example.test","media.test"})Add(item);
    Check(editor.Count.Text=="4 / 32" && editor.Items.Children.Count==4,"canonical duplicate and page capacity");
    Capture(editor,Path.Combine(path,"addresses.png"));
    Add("stream.test");
    Check(editor.Items.Children.Count==1 && editor.Previous.IsEnabled,"next page on add");
    var remove=(Button)((DockPanel)editor.Items.Children[0]).Children[0];
    Click(remove);Check(editor.Count.Text=="5 / 32","removal confirmation");
    Click(remove);Check(editor.Count.Text=="4 / 32","confirmed removal");
    Capture(editor,Path.Combine(path,"addresses-150.png"),144);
    pulse.Height=604;
    settings.Height=602;
    Capture(pulse,Path.Combine(path,"pulse.png"));
    Capture(settings,Path.Combine(path,"network.png"));
    pulse.Width=settings.Width=347;
    settings.Height=pulse.Height=SideDock.PanelSize.Height;
    SideDock.FitBody(pulse,new Size(pulse.Width,pulse.Height));
    SideDock.FitBody(settings,new Size(settings.Width,settings.Height));
    Capture(pulse,Path.Combine(path,"pulse-side.png"),144);
    Capture(settings,Path.Combine(path,"network-side.png"),144);
    pulse.Hide();settings.Hide();
  }finally{editor.Close();foreach(var file in folder.GetFiles()) file.Delete();folder.Delete();}
  var chart=(TrafficChart)pulse.FindName("Chart");
  var t=new DateTimeOffset(2026,12,7,0,0,0,TimeSpan.Zero);
  chart.SetWindow(60);chart.SetLines(true,true);chart.Present(new(300,12,"QA",t),t);
  Check(chart.CeilingMbps>=300,"300 Mbps does not clip");
  t=t.AddSeconds(2);chart.Present(new(2400,20,"QA",t),t);
  Check(chart.CeilingMbps>=2400,"2.4 Gbps does not clip");
  chart.SetLines(false,true);Check(chart.CeilingMbps<300,"hidden receive series no longer sets scale");
  chart.SetWindow(300);Check(chart.CeilingMbps<300,"range change respects selected series");
  pulse.CloseForOwner();settings.CloseForOwner();
  var f=new Fake();var model=new ConnectionRecovery(f);
  var d=await model.RunAsync(Adapter,false,_=>throw new Exception(),default);
  Check(d.Contains("Discord")&&d.Contains("YouTube")&&f.Clears==0&&f.Resolves==2,"manual DNS checks with no writes");
  var refused=await model.RunAsync(Adapter,true,_=>false,default);
  Check(refused.Contains("отменена")&&f.Clears==0,"refusal leaves cache untouched");
  var changed=await model.RunAsync(Adapter,true,_=>{f.Attachment="different";return true;},default);
  Check(changed.Contains("изменилась")&&f.Clears==0,"network change during consent blocks write");
  f=new Fake();int asks=0;
  settings=new NetworkSettingsWindow(()=>[Adapter],_=>{},_=>{},f,_=>{asks++;return true;});
  settings.RefreshAdapters();var recover=(Button)settings.FindName("ClearDns");
  recover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  for(int i=0;i<30&&!recover.IsEnabled;i++)await Task.Delay(20);
  Check(asks==1&&f.Clears==1&&f.Resolves==0&&f.WritesOther==0&&settings.RecoveryStatus.Text.Contains("очищен"),"one confirmed clear without DNS queries or other writes");
  settings.CloseForOwner();
  using var web=new WebView2();
  var host=new Window{Width=560,Height=645,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Left=-16000,Top=-16000,ShowInTaskbar=false,Content=web};
  host.Show();
  var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(path,"profile"),new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-component-update --disable-sync --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND\""));
  await web.EnsureCoreWebView2Async(env);
  web.CoreWebView2.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
  web.CoreWebView2.WebResourceRequested+=(_,e)=>{if(e.Request.Uri.StartsWith("http:",StringComparison.OrdinalIgnoreCase)||e.Request.Uri.StartsWith("https:",StringComparison.OrdinalIgnoreCase))e.Response=env.CreateWebResourceResponse(new MemoryStream(),403,"Offline QA","");};
  using var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("FOG.WebView2.wwwroot.index.html")!;
  var loaded=new TaskCompletionSource<bool>();web.NavigationCompleted+=(_,e)=>loaded.TrySetResult(e.IsSuccess);
  web.NavigateToString(await new StreamReader(stream).ReadToEndAsync());
  Check(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(12)),"embedded Home loaded in WebView");
  // Attach only the isolated browser to a real main window; never show that window or start Agent.
  var wired=new MainWindow();
  type.GetField("_webView",fields)!.SetValue(wired,web.CoreWebView2);
  await PartialHome(web,wired,path);
  await wired.StopNetworkModeAsync(StopFake);
  await Task.Delay(150);
  var shown=await web.ExecuteScriptAsync("document.body.dataset.status");
  Check(shown=="\"stopped\"","native handler delivers confirmed stopped through WebView to Home");
  type.GetField("_webView",fields)!.SetValue(wired,null);
  const string ready="renderPrime({status:'ready',title:'Готово',message:'',gameFilterEnabled:false,gameFilterBusy:false});";
  await web.ExecuteScriptAsync(ready);
  foreach(var (w,h,dpi) in new[]{(460,624,1.5),(560,645,1.0),(680,924,1.25)}) {
   await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",JsonSerializer.Serialize(new{width=w,height=h,deviceScaleFactor=dpi,mobile=false}));
   await Task.Delay(50);
   var ev=await web.ExecuteScriptAsync("(() => {const e=s=>document.querySelector(s), r=s=>e(s).getBoundingClientRect();const game=e('#gameFilterLabel'), st=e('.game-state');const textRange=document.createRange();textRange.selectNodeContents(e('.status-copy h1'));return {w:innerWidth, dims:[game.clientWidth,game.scrollWidth,st.clientWidth,st.scrollWidth,Math.round(r('#gameFilterSwitch').right-r('.game-state').right)], game:game.scrollWidth<=game.clientWidth+1&&st.scrollWidth<=st.clientWidth+1, heading:textRange.getBoundingClientRect().right<=r('#actionButton').left, rows:['#gameFilterSwitch','#openDiagnostics','#openNetworkSettings'].every(s=>r(s).width>innerWidth*.88&&r(s).bottom<=innerHeight+1)};})()");
   using var j=JsonDocument.Parse(ev);var v=j.RootElement;
   Check(v.GetProperty("w").GetInt32()==w&&v.GetProperty("game").GetBoolean()&&v.GetProperty("heading").GetBoolean()&&v.GetProperty("rows").GetBoolean(),"Home viewport "+w+"x"+h+" scale "+dpi+" "+ev);
  }
  var messages=new List<string>();web.CoreWebView2.WebMessageReceived+=(_,e)=>messages.Add(e.WebMessageAsJson);
  await web.ExecuteScriptAsync("document.getElementById('gameFilterSwitch').click(); document.getElementById('openDiagnostics').click(); document.getElementById('openNetworkSettings').click(); document.getElementById('actionButton').click(); document.getElementById('actionButton').click();");
  await Task.Delay(120);
  foreach(var cmd in new[]{"toggleGameFilter","openDiagnostics","openNetworkSettings"}) Check(messages.Count(m=>m.Contains("\""+cmd+"\""))==1,"one UI dispatch "+cmd);
  Check(messages.Count(m=>m.Contains("\"stopNetworkMode\""))==1&&!messages.Any(m=>m.Contains("\"close\"")),"top switch dispatches stop once, never close");
  var paused=await web.ExecuteScriptAsync("renderPrime({status:'stopped',title:'Выключен',message:'',gameFilterEnabled:false,gameFilterBusy:false}); var button=document.getElementById('actionButton');const pausedResult=[button.hidden,button.getAttribute('aria-checked'),document.getElementById('gameFilterSwitch').disabled];button.click();pausedResult;");
  Check(paused=="[false,\"false\",true]","stopped UI offers start and disables game mode");
  await Task.Delay(120);
  Check(messages.Count(m=>m.Contains("\"startNetworkMode\""))==1,"top switch dispatches start once from stopped");
  var state=await web.ExecuteScriptAsync("renderPrime({status:'vpnReady',title:'VPN',message:'',gameFilterEnabled:true,gameFilterBusy:true});[document.querySelector('#title').textContent,document.getElementById('gameFilterSwitch').disabled,document.getElementById('gameFilterSwitch').getAttribute('aria-checked')]");
  Check(state.Contains("Через VPN")&&state.Contains("true"),"VPN label and game busy state");
  const string showChecking="renderPrime({status:'checking',title:'Checking',message:'',gameFilterEnabled:false,gameFilterBusy:false});";
  const string showVpn="renderPrime({status:'vpnReady',title:'VPN',message:'',gameFilterEnabled:false,gameFilterBusy:false});";
  const string showStopped="renderPrime({status:'stopped',title:'Stopped',message:'',gameFilterEnabled:false,gameFilterBusy:false});";
  const string readFrames="[...document.querySelectorAll('.fog-connection-frame:not(.fog-connection-mid)')].map(e=>Number(getComputedStyle(e).opacity))";
  async Task<double[]> Opacity()=>JsonSerializer.Deserialize<double[]>(await web.ExecuteScriptAsync(readFrames))!;
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='false';"+showChecking);
  await Task.Delay(480);
  Check(await web.ExecuteScriptAsync("[...document.querySelectorAll('.fog-connection-frame > .fog-art-svg')].every(i=>i.namespaceURI==='http://www.w3.org/2000/svg'&&i.viewBox.baseVal.width>0&&i.querySelectorAll('path').length>5)")=="true","all supplied local SVG frames decoded");
  var load=await Opacity();
  for(int wait=0; wait<15&&!load.SequenceEqual(new[]{1d,0d});wait++){await Task.Delay(60);load=await Opacity();}
  Check(load.SequenceEqual(new[]{1d,0d}),"checking shows only first illustration");
  Check(await web.ExecuteScriptAsync("getComputedStyle(document.querySelector('.fog-connection-start .particle')).animationPlayState")=="\"running\"","loading CSS motion runs while visible");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='true';");
  Check(await web.ExecuteScriptAsync("getComputedStyle(document.querySelector('.fog-connection-start .particle')).animationPlayState")=="\"paused\"","loading CSS motion pauses when hidden");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='false';"+ready+readFrames);
  var overlap=await Opacity();
  var frameTimer=System.Diagnostics.Stopwatch.StartNew();
  while(!overlap.All(v=>v>0&&v<1) && frameTimer.ElapsedMilliseconds<500){
    await Task.Delay(24);
    overlap=await Opacity();
  }
  Check(overlap.All(v=>v>0&&v<1),"crossfade renders both frames without a blank cut "+string.Join(",",overlap));
  await Task.Delay((int)Math.Max(0,620-frameTimer.ElapsedMilliseconds));
  Check((await Opacity()).SequenceEqual(new[]{0d,1d}),"ready settles on second illustration");
  await web.ExecuteScriptAsync(showVpn+readFrames);
  Check((await Opacity()).SequenceEqual(new[]{0d,1d}),"VPN ready preserves final frame");
  Check(await web.ExecuteScriptAsync("getComputedStyle(document.querySelector('.fog-connection-ready .fog-art-svg')).filter==='none'")=="true","VPN final illustration has no color filter");
  const string readyArt="document.querySelector('.fog-connection-ready .estrobo_animation')";
  var readyMotion=await web.ExecuteScriptAsync("(() => {const a="+readyArt+".getAnimations();return a.map(i=>i.animationName).sort();})()");
  Check(readyMotion=="[\"floatAndBounce\",\"strobe\"]","final traces retain original float and light animations");
  var colors=await web.ExecuteScriptAsync("(() => { const p="+readyArt+";const a=p.getAnimations().find(x=>x.animationName==='strobe');a.pause();a.currentTime=0;const c1=getComputedStyle(p).fill;a.currentTime=200;const c2=getComputedStyle(p).fill;a.play();return [c1,c2];})()");
  var samples=JsonSerializer.Deserialize<string[]>(colors)!;
  Check(samples.Length==2&&samples[0]!=samples[1],"light changes color within the original vector");
  Check(await web.ExecuteScriptAsync("getComputedStyle(document.querySelector('.fog-connection-start .particle')).animationPlayState==='paused'")=="true","outgoing loader stops after connection");
  await web.ExecuteScriptAsync(showChecking+readFrames);
  await Task.Delay(125);
  var reverse=await Opacity();
  Check(reverse.All(v=>v>0&&v<1),"reconnection crossfades back to first frame");
  await web.ExecuteScriptAsync(ready+readFrames);
  await Task.Delay(560);
  Check((await Opacity()).SequenceEqual(new[]{0d,1d}),"rapid reversal settles to latest connection state");
  await web.ExecuteScriptAsync(showStopped+readFrames);
  await Task.Delay(560);
  Check((await Opacity()).SequenceEqual(new[]{.55d,0d}),"stopped never shows success");
  var media=JsonSerializer.Serialize(new{features=new[]{new{name="prefers-reduced-motion",value="reduce"}}});
  await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",media);
  await web.ExecuteScriptAsync(showChecking+readFrames);
  Check((await Opacity()).SequenceEqual(new[]{1d,0d})&&await web.ExecuteScriptAsync("document.querySelector('.fog-connection-art').getAnimations({subtree:true}).length===0")=="true","reduced motion swaps frames without animation");
  await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[]}");
  const string shape="(() => {const zone=document.querySelector('.fog-connection-art').getBoundingClientRect();const button=document.querySelector('#gameFilterSwitch').getBoundingClientRect();return [...document.querySelectorAll('.fog-connection-frame > .fog-art-svg')].every(i=>{const r=i.getBoundingClientRect();return r.width>0&&r.height>0&&r.left>=zone.left-1&&r.right<=zone.right+1&&r.top>=zone.top-1&&r.bottom<=zone.bottom+1&&r.bottom<button.top&&i.preserveAspectRatio.baseVal.align===6;});})()";
  foreach(var (w,h,dpi) in new[]{(390,420,2.0),(460,624,1.5),(560,645,1.0),(680,924,1.25)}) {
   await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",JsonSerializer.Serialize(new{width=w,height=h,deviceScaleFactor=dpi,mobile=false}));
   await Task.Delay(55);
   Check(await web.ExecuteScriptAsync(shape)=="true","both SVGs fit above controls at "+w+"x"+h+" scale "+dpi);
  }
  await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",JsonSerializer.Serialize(new{width=460,height=624,deviceScaleFactor=1.5,mobile=false}));
  await web.ExecuteScriptAsync(ready+readFrames);
  await Task.Delay(680);
  using(var snap=JsonDocument.Parse(await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot","{\"format\":\"png\"}"))) {
    var png=Convert.FromBase64String(snap.RootElement.GetProperty("data").GetString()!);
    File.WriteAllBytes(Path.Combine(path,"ready-150.png"),png);
    using var frameStream=new MemoryStream(png);
    var bitmap=System.Windows.Media.Imaging.BitmapFrame.Create(frameStream);
    var pixels=new System.Windows.Media.Imaging.FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
    // Inspect the composited server, not the underlying SVG before CSS filters.
    int w=pixels.PixelWidth,h=pixels.PixelHeight;
    var area=new Int32Rect(w/3,h/4,w/3,h/5);
    var bgra=new byte[area.Width*area.Height*4];
    pixels.CopyPixels(area,bgra,area.Width*4,0);
    int blue=0;
    for(int i=0;i<bgra.Length;i+=4)
        if(bgra[i]>bgra[i+2]+26 && bgra[i]>bgra[i+1]+14) blue++;
    Check(blue>area.Width*area.Height/50,"ready server keeps original blue panels after compositing: "+blue);
  }
  await Task.Delay(1350);
  Check(await web.ExecuteScriptAsync(readyArt+".getAnimations().some(a=>a.playState==='running')")=="true","only active ready artwork keeps its authored glow");
  const string pathTrack="document.querySelector('.fog-path-track')";
  const string pathPulse="document.querySelector('.fog-path-pulse')";
  string pathState="["+pathPulse+".getAnimations().length,Number(getComputedStyle("+pathTrack+",'::before').opacity)]";
  Check(await web.ExecuteScriptAsync(pathState)=="[0,1]","ready route is solid and requires no animation");
  await web.ExecuteScriptAsync(showChecking+pathState);
  await Task.Delay(480);
  Check(await web.ExecuteScriptAsync(pathState)=="[1,0]","checking shows moving pulse without ready line");
  var pulseStart=await web.ExecuteScriptAsync("getComputedStyle("+pathPulse+").transform");
  await Task.Delay(140);
  Check(pulseStart!=await web.ExecuteScriptAsync("getComputedStyle("+pathPulse+").transform"),"pulse moves along path");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='true';");
  Check(await web.ExecuteScriptAsync("getComputedStyle("+pathPulse+").animationPlayState")=="\"paused\"","route pulse pauses offscreen");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='false';renderPrime({status:'needsAttention',title:'Failed',message:'',gameFilterEnabled:false,gameFilterBusy:false});"+pathState);
  await Task.Delay(480);
  Check(await web.ExecuteScriptAsync(pathState)=="[0,0]"&&await web.ExecuteScriptAsync("getComputedStyle("+pathTrack+").maskImage!=='none'")=="true","failure neither pulses nor shows success and leaves line incomplete");
  await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[{\"name\":\"prefers-reduced-motion\",\"value\":\"reduce\"}]}");
  await web.ExecuteScriptAsync(showChecking+pathState);
  Check(await web.ExecuteScriptAsync(pathState)=="[0,0]","reduced-motion checking has no moving pulse");
  await web.ExecuteScriptAsync(ready+pathState);
  Check(await web.ExecuteScriptAsync(pathState)=="[0,1]","reduced-motion ready displays static line");
  const string routeFits="(() => {const a=document.querySelector('.fog-path').getBoundingClientRect();const b=document.querySelector('#gameFilterSwitch').getBoundingClientRect();return a.bottom<b.top&&[...document.querySelectorAll('.fog-path-node')].every(e=>e.scrollWidth<=e.clientWidth);})()";
  foreach(var (w,h,dpi) in new[]{(390,420,2.0),(460,624,1.5),(560,645,1.0),(680,924,1.25)}) {
    await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",JsonSerializer.Serialize(new{width=w,height=h,deviceScaleFactor=dpi,mobile=false}));
    Check(await web.ExecuteScriptAsync(routeFits)=="true","path and captions fit "+w+"x"+h);
  }
  const string middle="document.querySelector('.fog-connection-mid')";
  const string checkingArt="Number(getComputedStyle("+middle+").opacity)";
  Check(await web.ExecuteScriptAsync("document.querySelectorAll('.fog-connection-frame > .fog-art-svg').length===3")=="true","all three assets are embedded");
  await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[]}");
  const string showService="renderPrime({status:'testingDiscord',title:'Testing',message:'',gameFilterEnabled:false,gameFilterBusy:false});";
  await web.ExecuteScriptAsync(showService+checkingArt);
  await Task.Delay(520);
  Check(await web.ExecuteScriptAsync(checkingArt)=="1" && (await Opacity()).SequenceEqual(new[]{0d,0d}),"real checking phase shows the third supplied animation alone");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='true';");
  Check(await web.ExecuteScriptAsync("getComputedStyle("+middle+".querySelector('#strobe_led1')).animationPlayState")=="\"paused\"","middle motion pauses offscreen");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='false';"+showChecking+checkingArt);
  await Task.Delay(520);
  await web.ExecuteScriptAsync(ready+checkingArt);
  await Task.Delay(165);
  var midOpacity=JsonSerializer.Deserialize<double>(await web.ExecuteScriptAsync(checkingArt));
  Check(midOpacity>.2,"fast startup still visibly includes the third frame");
  await Task.Delay(550);
  Check(await web.ExecuteScriptAsync(checkingArt)=="0" && (await Opacity()).SequenceEqual(new[]{0d,1d}),"third frame yields smoothly to final art");
  var assets=await web.ExecuteScriptAsync("(() => {const x=document.querySelector('.fog-connection-ready > .fog-art-svg');const first=x.children[0];return first.getAttribute('fill')==='#4054B2' && ![...x.children].some(n=>n.getAttribute('filter')==='url(#filter0_i_163_1030)');})()");
  Check(assets=="true","white platform and outline absent from final SVG");
  using(var snap36=JsonDocument.Parse(await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot","{\"format\":\"png\"}"))) {
    File.WriteAllBytes(Path.Combine(path,"final-40.png"),Convert.FromBase64String(snap36.RootElement.GetProperty("data").GetString()!));
  }
  var exact=await web.ExecuteScriptAsync("(() => {const start=document.querySelector('.fog-connection-start .particle');const mid=document.querySelector('.fog-connection-mid #strobe_led1');return start.getAnimations().some(a=>a.animationName==='floatUp')&&mid.getAnimations().some(a=>a.animationName==='estroboscopico');})()");
  Check(exact=="true","startup particles and middle LEDs use source keyframes");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='true';");
  Check(await web.ExecuteScriptAsync(readyArt+".getAnimations().every(a=>a.playState==='paused')")=="true","final light pauses when the app is hidden");
  await web.ExecuteScriptAsync("document.documentElement.dataset.hidden='false';");
  const string centered="(() => {const a=document.querySelector('.fog-connection-art');const r=a.getBoundingClientRect();const icon=[...a.querySelectorAll('.fog-art-svg')];return !a.querySelector('.fog-path-title')&&a.querySelectorAll('.fog-path-node').length===3&&icon.length===3&&icon.every(el=>{const b=el.getBoundingClientRect();return Math.abs(b.left+b.width/2-r.left-r.width/2)<=1&&b.width>0});})()";
  foreach(var (w,h,dpi) in new[]{(390,420,2.0),(460,624,1.5),(560,645,1.0),(680,924,1.25)}) {
    await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",JsonSerializer.Serialize(new{width=w,height=h,deviceScaleFactor=dpi,mobile=false}));
    Check(await web.ExecuteScriptAsync(centered)=="true","all three vectors centered, heading gone, labels kept at "+w+"x"+h);
  }
  var idle=await web.ExecuteScriptAsync("stageLastInput=performance.now()-60001;updateStageIdle();document.documentElement.dataset.stageIdle==='true'&&"+readyArt+".getAnimations().every(a=>a.playState==='paused')");
  Check(idle=="true","after one minute of no input visible artwork pauses");
  var wake=await web.ExecuteScriptAsync("window.dispatchEvent(new KeyboardEvent('keydown',{key:'Shift'}));document.documentElement.dataset.stageIdle==='false'&&"+readyArt+".getAnimations().some(a=>a.playState==='running')");
  Check(wake=="true","input resumes animation when ready");
  string off="document.querySelector('.fog-connection-art').getAnimations({subtree:true}).length===0";
  Check(await web.ExecuteScriptAsync(showStopped+off)=="true","turning the mode off stops every decorative animation immediately");
  Check(await web.ExecuteScriptAsync("window.dispatchEvent(new Event('focus'));"+off)=="true","returning to an off window never restarts motion");
  const string bubbles="(() => {const root=document.querySelector('.fog-connection-start');return [...root.querySelectorAll('.particle')].map(e=>{const s=getComputedStyle(e);return [s.fill,s.transform,s.opacity,e.getAnimations().length];});})()";
  var sample=await web.ExecuteScriptAsync(bubbles);
  using(var snap=JsonDocument.Parse(sample)) {
    Check(snap.RootElement.GetArrayLength()==9&&snap.RootElement.EnumerateArray().All(x=>x[2].GetString()=="1"&&x[3].GetInt32()==0),"all nine bubbles visible without animation while off");
  }
  await Task.Delay(350);
  Check(sample==await web.ExecuteScriptAsync(bubbles),"off bubbles retain color and position");
  using(var offScreen=JsonDocument.Parse(await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot","{\"format\":\"png\"}"))) {
    File.WriteAllBytes(Path.Combine(path,"off-40.png"),Convert.FromBase64String(offScreen.RootElement.GetProperty("data").GetString()!));
  }
  host.Close();
 }
 static async Task PartialHome(WebView2 web,MainWindow wired,string path) {
  // Only the outgoing render path is attached. No MainWindow.Loaded or Agent command handler.
  var render=typeof(MainWindow).GetMethod("RenderSnapshotAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
  var monitor=typeof(MainWindow).GetField("_monitorStatus",BindingFlags.Instance|BindingFlags.NonPublic)!;
  async Task Show(AgentSnapshot snapshot,string status,string title) {
   await (Task)render.Invoke(wired,[snapshot,null])!;
   string[] expected=[status=="partial"?"ready":status,title];
   bool Matches(string json)=>JsonSerializer.Deserialize<string[]>(json)?.SequenceEqual(expected)==true;
   const string read="[document.body.dataset.status,document.getElementById('title').textContent]";
   var actual=await web.ExecuteScriptAsync(read);
   for(int i=0;i<30 && !Matches(actual);i++){await Task.Delay(10);actual=await web.ExecuteScriptAsync(read);}
   Check((string?)monitor.GetValue(wired)==status && Matches(actual),$"Home {snapshot.Connectivity?.Status??"legacy"} -> {status}: {actual}");
  }
  var at=DateTimeOffset.UtcNow.AddSeconds(-65);
  var healthy=Ui47.Snapshot(at);
  var limited=Ui47.Snapshot(at,youtube:"rate-limit");
  await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[{\"name\":\"prefers-reduced-motion\",\"value\":\"reduce\"}]}");
  await Show(healthy with{Connectivity=null},"ready","Активен");
  await Show(limited,"partial","Частичный доступ");
  await Show(limited with{Connectivity=limited.Connectivity! with{MeasuredAt=at.AddMinutes(-3)}},"recovering","Проверяем сеть");
  Check(await web.ExecuteScriptAsync("!actionButton.hidden && actionButton.getAttribute('aria-checked')==='true' && message.textContent==='Нет свежих данных.' && getComputedStyle(message).display!=='none'")=="true","expired partial keeps the active switch and explains freshness");
  await Show(limited with{Probes=[],Connectivity=new("offline","no-link",at,[],"nolink")},"needsAttention","Нет подключения");
  Check(await web.ExecuteScriptAsync("!actionButton.hidden && actionButton.getAttribute('aria-checked')==='true' && actionButton.getAttribute('aria-label')==='Выключить сетевой режим'")=="true","offline running engine offers stop");
  await Show(limited with{EngineRunning=false,TransportMode="stopped",Probes=[],Connectivity=new("offline","no-link",at,[],"nolink")},"needsAttention","Нет подключения");
  Check(await web.ExecuteScriptAsync("!actionButton.hidden && actionButton.getAttribute('aria-checked')==='false' && actionButton.getAttribute('aria-label')==='Повторить подключение'")=="true","offline offers retry, not stop");
  await Show(healthy with{Connectivity=healthy.Connectivity! with{Context="tunnel"},TransportMode="direct",EngineRunning=false},"vpnReady","Через VPN");
  // Compare rendered geometry and style, not the changing status string or individual SVG pixels.
  const string appearance="""
   (() => {
     const nodes=document.querySelectorAll('.status-copy h1,#title,#actionButton,.fog-connection-frame,.fog-path-track,.fog-path-node,#gameFilterSwitch,#openDiagnostics,#openNetworkSettings');
     return Array.from(nodes,e=>{
       const r=e.getBoundingClientRect(), s=getComputedStyle(e), p=getComputedStyle(e,'::before');
       return [e.className,r.x,r.y,r.width,r.height,s.color,s.background,s.font,s.opacity,s.transform,
               p.backgroundColor,p.left,p.right,p.opacity,p.transform];
     });
   })()
   """;
  const string fits="""
   (() => {
     const q=s=>document.querySelector(s), box=s=>q(s).getBoundingClientRect();
     const button=box('#actionButton'), art=box('.fog-connection-ready > svg');
     const rows=['#gameFilterSwitch','#openDiagnostics','#openNetworkSettings'].map(box);
     const fitsText=selector=>{
       const range=document.createRange();range.selectNodeContents(q(selector));
       const text=range.getBoundingClientRect();
       return range.getClientRects().length===1 && text.width>0 && text.left>=0 &&
              text.right<=button.left+1 && text.bottom<=art.top+1;
     };
     return fitsText('.status-copy h1') && fitsText('#title') &&
       button.width>0 && button.top>=0 && button.right<=innerWidth+1 &&
       art.width>0 && art.bottom<=rows[0].top &&
       rows.every((r,i)=>r.width>0 && r.left>=0 && r.right<=innerWidth+1 &&
         r.bottom<=(rows[i+1]?.top??innerHeight)+1);
   })()
   """;
  foreach(var (w,h,dpi) in new[]{(390,420,2.0),(460,624,1.5),(560,645,1.0),(680,924,1.25)}) {
   await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",JsonSerializer.Serialize(new{width=w,height=h,deviceScaleFactor=dpi,mobile=false}));
   await Show(healthy,"ready","Активен");
   const string compareGlass = """
     (() => {
       const css = [...document.querySelectorAll('style')].find(x=>x.textContent.includes('/* Glass v3 */'));
       if(!css) return false;
       const data=css.textContent;
       const boxes=()=>JSON.stringify([...document.querySelectorAll('.status-copy h1,#title,#actionButton,.fog-connection-art,.fog-path-node,#gameFilterSwitch,#openDiagnostics,#openNetworkSettings')].map(e=>{
         const r=e.getBoundingClientRect();return [r.x,r.y,r.width,r.height];
       }));
       const before=boxes();
       try{
         css.textContent=data.slice(0,data.indexOf('/* Glass v3 */'));
         return boxes()===before;
       }finally{css.textContent=data;}
     })()
     """;
   Check(await web.ExecuteScriptAsync(compareGlass)=="true",$"v3 vs 48.2 same bounds {w}x{h} @{dpi}");
   Check(await web.ExecuteScriptAsync("getComputedStyle(document.querySelector('#openDiagnostics'),'::before').animationName==='none' && getComputedStyle(document.querySelector('.fog-path-node'),'::before').animationName==='none'")=="true","no Glass motion in reduced mode");
   var original=await web.ExecuteScriptAsync(appearance);
   await Show(limited,"partial","Частичный доступ");
   Check(original!="null" && original==await web.ExecuteScriptAsync(appearance),$"partial matches active layout and artwork {w}x{h} @{dpi}");
   Check(await web.ExecuteScriptAsync($"innerWidth==={w} && innerHeight==={h} && "+fits)=="true",$"partial title, switch, illustration and rows fit {w}x{h} @{dpi}");
   if(w==460) {
    using var snap=JsonDocument.Parse(await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot","{\"format\":\"png\"}"));
    File.WriteAllBytes(Path.Combine(path,"partial-150.png"),Convert.FromBase64String(snap.RootElement.GetProperty("data").GetString()!));
   }
  }
  const string active="""
   actionButton.getAttribute('role')==='switch' && actionButton.getAttribute('aria-checked')==='true' &&
   actionButton.getAttribute('aria-label')==='Выключить сетевой режим' && !actionButton.disabled && !actionButton.hidden &&
   !gameFilterSwitch.disabled && gameFilterSwitch.getAttribute('aria-checked')==='true' &&
   getComputedStyle(document.getElementById('message')).display==='none' &&
   getComputedStyle(document.querySelector('.fog-connection-ready')).opacity==='1' &&
   getComputedStyle(document.querySelector('.fog-path-track'),'::before').opacity==='1'
   """;
  Check(await web.ExecuteScriptAsync(active)=="true","partial retains active artwork, stop action and manual game selection");
  var commands=new List<string>();
  var delivered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
  void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e) {
   using var json=JsonDocument.Parse(e.WebMessageAsJson);
   var root=json.RootElement;
   string? cmd=root.ValueKind==JsonValueKind.Object && root.TryGetProperty("command",out var value) &&
       value.ValueKind==JsonValueKind.String ? value.GetString() : null;
   commands.Add(cmd??"unexpected");
   if(cmd=="openDiagnostics")delivered.TrySetResult(true);
  }
  web.CoreWebView2.WebMessageReceived+=Receive;
  try {
   // The following Pulse command is an ordered message barrier for the two clicks.
   Check(await web.ExecuteScriptAsync("actionButton.click();actionButton.click();document.getElementById('openDiagnostics').click();actionButton.disabled")=="true","partial disables switch after first click");
   await Task.WhenAny(delivered.Task,Task.Delay(TimeSpan.FromSeconds(2)));
   Check(commands.SequenceEqual(["stopNetworkMode","openDiagnostics"]),"partial posts one stop only, never restart, retry or close: "+string.Join(",",commands));
  }finally{
   web.CoreWebView2.WebMessageReceived-=Receive;
   await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[]}");
  }
 }
 internal sealed class Fake:IRecoveryPlatform {
  public bool SupportsDnsChanges=>false;
  public string Attachment="first";public bool Safe=true,Throw;
  public int Resolves,Clears,WritesOther;
  public DnsAnswer Initial=DnsAnswer.NameError;
  public Task<RecoverySnapshot> CaptureAsync(AdapterView a,CancellationToken t)=>Task.FromResult(new RecoverySnapshot(a.Id,Attachment,Safe,Safe?"":"protected fixture",new OriginalDns(DnsMode.Automatic,["192.0.2.53"],DnsMode.Automatic,[])));
  public Task<DnsObservation> ResolveAsync(bool comparison,CancellationToken t){Resolves++;var a=comparison||Clears>0?DnsAnswer.Ok:Initial;return Task.FromResult(new DnsObservation(a,a==DnsAnswer.Ok?["192.0.2.10"]:[]));}
  public Task<AddressObservation> CheckAddressAsync(DnsObservation d,bool comparison,CancellationToken t)=>Task.FromResult(new AddressObservation(d.Answer==DnsAnswer.Ok));
  public Task ClearCacheAsync(RecoverySnapshot s,CancellationToken t){Clears++;if(Throw)throw new IOException("fake failure");return Task.CompletedTask;}
  public Task SaveOriginalAsync(RecoverySnapshot s,CancellationToken t){WritesOther++;throw new InvalidOperationException();}
  public Task ApplyDnsAsync(RecoverySnapshot s,CancellationToken t){WritesOther++;throw new InvalidOperationException();}
  public Task RestoreDnsAsync(RecoverySnapshot s,CancellationToken t){WritesOther++;throw new InvalidOperationException();}
 }
}



