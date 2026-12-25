#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FOG.Agent;
using FOG.Protocol;

namespace FOG.WebView2;

public partial class AddressButton : UserControl
{
    public AddressButton()
    {
        InitializeComponent();
        IsVisibleChanged+=(_,_)=>RefreshLabel();
    }
    private void RefreshLabel()
    {
        OpenAddresses.ToolTip=LocalMode.Enabled ? "Мои адреса · адаптация включена в настройках" : "Мои адреса · адаптация выключена";
    }
    private void Open(object sender,RoutedEventArgs e)
    {
        var owner=Window.GetWindow(this);
        if(owner.Owner is MainWindow root)
            root.Panels.Addresses(owner,returnFocus:OpenAddresses);
    }
}

public partial class AddressWindow : Window
{
    private readonly CancellationTokenSource _stop=new();
    private readonly DomainRules _rules;
    private const int PageSize=4;
    private int _page;
    private string? _pendingRemoval;
    private bool _busy;
    internal AddressWindow(string? directory=null)
    {
        _rules=new DomainRules(directory??Path.Combine(LocalMode.DirectoryPath,"domains-v1"));
        InitializeComponent();
        SizeChanged+=(_,e)=>{
            double inset=e.NewSize.Width<416 ? 16 : 22;
            bool small=e.NewSize.Height<560;
            AddressBody.Margin=new Thickness(inset,small?8:16,inset,small?6:16);
            AddressTitle.Margin=new Thickness(0,0,0,small?6:18);
            AdaptiveHeader.Margin=new Thickness(0,0,0,small?4:14);
        };
        AutoMode.IsChecked=LocalMode.Enabled;
        Closed+=(_,_)=>{ _stop.Cancel(); _stop.Dispose(); };
        Loaded+=(_,_)=>Host.Focus();
        Run(()=>Render());
    }

    private void Run(Action operation)
    {
        try { operation(); }
        catch(ArgumentException) {Status.Text="Введите домен без https://, пути и порта.";}
        catch(InvalidOperationException) {Status.Text="Лимит адресов исчерпан или список недоступен.";}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {Status.Text="Не удалось прочитать или сохранить адреса.";}
    }

    private void Toggle(object sender,RoutedEventArgs e)
    {
        Run(()=>{
            LocalMode.Set(AutoMode.IsChecked==true);
            Status.Text="Перезапустите FOG для применения.";
        });
        AutoMode.IsChecked=LocalMode.Enabled;
    }
    private void Typed(object s,TextChangedEventArgs e) => Placeholder.Visibility=Host.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    private void KeyPressed(object s,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){ e.Handled=true; Close(); }
        else if(e.Key==Key.Enter && Host.IsKeyboardFocused && !_busy){ e.Handled=true; AddClick(s,e); }
    }
    private void CloseClick(object s,RoutedEventArgs e)=>Close();
    private void Prev(object s,RoutedEventArgs e)=>Run(()=>{_page--;Render();});
    private void Forward(object s,RoutedEventArgs e)=>Run(()=>{_page++;Render();});
    private void AddClick(object s,RoutedEventArgs e)=>Run(()=>{
        var host=DomainName.Parse(Host.Text.Trim());
        var exists=_rules.Read(host)!=null;
        _rules.Add(host);
        Host.Clear();
        Host.Focus();
        Render(host);
        Status.Text=exists?"Этот адрес уже есть.":"Адрес сохранён на этом компьютере.";
    });

    private void Render(string? reveal=null)
    {
        _pendingRemoval=null;
        var entries=_rules.List();
        int pages=Math.Max(1,(entries.Length+PageSize-1)/PageSize);
        if(reveal!=null) _page=Array.FindIndex(entries,x=>x.Domain==reveal)/PageSize;
        _page=Math.Clamp(_page,0,pages-1);
        Navigation.Visibility=pages>1?Visibility.Visible:Visibility.Collapsed;
        PageNumber.Text=$"{_page+1} / {pages}";
        Previous.IsEnabled=_page>0;
        Next.IsEnabled=_page+1<pages;
        Count.Text=$"{entries.Length} / 32";
        Items.Children.Clear();
        if(entries.Length==0)
            Items.Children.Add(new TextBlock{Text="Сохранённых адресов пока нет",HorizontalAlignment=HorizontalAlignment.Center,
                Foreground=new SolidColorBrush(Color.FromRgb(170,181,191))});
        foreach(var entry in entries.Skip(_page*PageSize).Take(PageSize))
        {
            string host=entry.Domain;
            var row=new DockPanel{Height=49};
            var remove=new Button{Content="\uE74D",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=14,
                ToolTip="Удалить "+host,Margin=new Thickness(6,0,0,0)};
            AutomationProperties.SetName(remove,"Удалить "+host);
            remove.Click+=(_,_)=>Run(()=>{
                if(_pendingRemoval!=host)
                {
                    _pendingRemoval=host;
                    Status.Text="Для удаления нажмите корзину ещё раз.";
                    return;
                }
                _rules.Remove(host);
                Render();
                Status.Text="Адрес удалён.";
                Host.Focus();
            });
            var check=new Button{Content="Проверить",ToolTip="Один запрос HTTPS к "+host};
            AutomationProperties.SetName(check,"Проверить "+host);
            check.Click+=async (_,_)=>await Probe(host);
            foreach(var button in new[]{remove,check}){DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);}
            var label=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
            label.Children.Add(new TextBlock{Text=host,ToolTip=host,TextTrimming=TextTrimming.CharacterEllipsis});
            var last=entry.Recent.LastOrDefault();
            label.Children.Add(new TextBlock{FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Brushes.LightSteelBlue,Text=last==null?"Не проверялся":
                last.Verification!="accepted"?"Нет подтверждения HTTPS":
                (last.FallbackResult==AttemptStatus.Connected ? last.First==FirstChoice.Primary : last.First==FirstChoice.Standby)
                ?"HTTPS · резервный адрес":"HTTPS · основной адрес"});
            row.Children.Add(label);
            Items.Children.Add(row);
        }
    }

    internal static string StatusFor(AddressCheck result) => result switch
    {
        AddressCheck.Responded=>"HTTPS отвечает.",
        AddressCheck.Page=>"Страница доступна. Чаты не проверялись.",
        AddressCheck.Unavailable=>"Проверьте сеть, VPN и наличие правила.",
        AddressCheck.MissingName=>"DNS не нашёл адрес.",
        AddressCheck.Refused=>"DNS отклонил запрос.",
        AddressCheck.DnsTimeout=>"Истекло время ожидания DNS.",
        AddressCheck.Dns=>"Нет ответа DNS.",
        AddressCheck.Tcp=>"TCP-соединение не установлено.",
        AddressCheck.TlsRejected=>"TLS отклонён. Проверьте дату и время.",
        AddressCheck.Tls=>"Не удалось установить TLS.",
        AddressCheck.Login=>"Сервис запросил авторизацию.",
        AddressCheck.Redirect=>"Перенаправление. Проверьте в браузере.",
        AddressCheck.Forbidden=>"Сервис отказал в доступе.",
        AddressCheck.Unsupported=>"Сайт не принимает запрос HEAD.",
        AddressCheck.Later=>"Лимит запросов. Повторите позже.",
        AddressCheck.Server=>"Ошибка сервера. Повторите позже.",
        AddressCheck.Unexpected=>"Получен неожиданный ответ.",
        AddressCheck.TimedOut=>"Истекло время ожидания.",
        _=>"Ответ HTTPS не подтверждён."
    };

    private async Task Probe(string host)
    {
        if(_busy)return;
        _pendingRemoval=null;
        _busy=true;
        Editor.IsEnabled=Items.IsEnabled=Navigation.IsEnabled=false;
        Status.Text="Проверяем HTTPS…";
        try
        {
            int result=await AgentClient.CheckAddressAsync(host,_stop.Token);
            if(!IsVisible)return;
            Status.Text=StatusFor((AddressCheck)result);
            Run(()=>Render(host));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        { if(IsVisible) Status.Text="Проверка прервана или Agent недоступен."; }
        finally
        {
            _busy=false;
            Editor.IsEnabled=Items.IsEnabled=Navigation.IsEnabled=true;
            if(IsVisible)Host.Focus();
        }
    }
}
