using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiteBrowser
{
 public record Tile(string Name, string Url);
 public class BrowserTab { public WebView2? View; public Border Header = null!; public TextBlock TitleText = null!; }
 public class BrowserSettings
 {
  public double TabScale { get; set; } = 1;
  public double SearchScale { get; set; } = 1;
  public double TileScale { get; set; } = 1;
  public double Opacity { get; set; } = 50;
  public string Theme { get; set; } = "Default";
  public string Wallpaper { get; set; } = "";
  public string FontFile { get; set; } = "";
  public List<string> Extensions { get; set; } = new();
  public List<string> DisabledExtensions { get; set; } = new();
 }
 public partial class MainWindow : Window
 {
  const string SearchUrl = "https://www.google.com/search?q=";
  static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiteBrowser");
  static readonly string TilesFile = Path.Combine(DataDir, "tiles.json");
  static readonly string SettingsFile = Path.Combine(DataDir, "settings.json");
  static readonly string HistoryFile = Path.Combine(DataDir, "search-history.json");
  CoreWebView2Environment? env;
  readonly List<BrowserTab> tabs = new();
  BrowserTab? current;
  List<Tile> tiles = new();
  List<string> history = new();
  BrowserSettings settings = new();
  bool panelDirty;
  string activePage = "main";
  bool resizingTabs;
  double resizeStartY;
  double resizeStartScale;
  [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

  public MainWindow()
  {
   InitializeComponent();
   Directory.CreateDirectory(DataDir);
   LoadTiles(); LoadSettings(); LoadHistory(); RenderTiles(); ApplySettings();
   Loaded += OnLoaded;
   SizeChanged += (_, _) => LayoutTabs();
   StateChanged += (_, _) => RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
   TabResizeGrip.MouseLeftButtonDown += TabResize_Down;
   TabResizeGrip.MouseMove += TabResize_Move;
   TabResizeGrip.MouseLeftButtonUp += TabResize_Up;
  }
  protected override void OnSourceInitialized(EventArgs e)
  {
   base.OnSourceInitialized(e); var hwnd = new WindowInteropHelper(this).Handle;
   HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
   int dark=1, acrylic=3, round=2; DwmSetWindowAttribute(hwnd,20,ref dark,4); DwmSetWindowAttribute(hwnd,38,ref acrylic,4); DwmSetWindowAttribute(hwnd,33,ref round,4);
  }
  async void OnLoaded(object sender, RoutedEventArgs e)
  {
   var opts = new CoreWebView2EnvironmentOptions("--enable-low-end-device-mode --disable-background-networking --renderer-process-limit=4 --js-flags=--max-old-space-size=192");
   env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir,"profile"), opts); NewTab();
  }
  BrowserTab NewTab(string? url=null)
  {
   var tab=new BrowserTab();
   tab.TitleText=new TextBlock{Text="Новая вкладка",Foreground=Brushes.White,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,4,0)};
   var close=new Button{Content="✕",FontSize=10,Width=22,Height=22,Margin=new Thickness(0,0,5,0),Style=(Style)FindResource("SqBtn")}; close.Click+=(_,_)=>CloseTab(tab);
   var grid=new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)}); grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto}); grid.Children.Add(tab.TitleText); Grid.SetColumn(close,1); grid.Children.Add(close);
   tab.Header=new Border{Height=32,Width=170,CornerRadius=new CornerRadius(10),Margin=new Thickness(0,0,4,0),Background=Brushes.Transparent,Child=grid,Cursor=Cursors.Hand};
   System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(tab.Header,true);
   tab.Header.MouseLeftButtonDown+=(_,_)=>Select(tab); tab.Header.MouseDown+=(_,ev)=>{if(ev.ChangedButton==MouseButton.Middle)CloseTab(tab);};
   tabs.Add(tab); TabStrip.Children.Add(tab.Header); LayoutTabs(); Select(tab); if(url!=null)_=Navigate(tab,url); return tab;
  }
  void CloseTab(BrowserTab tab){int i=tabs.IndexOf(tab);tabs.Remove(tab);TabStrip.Children.Remove(tab.Header);if(tab.View!=null){ViewHost.Children.Remove(tab.View);tab.View.Dispose();}if(tabs.Count==0){Close();return;}if(current==tab){current=null;Select(tabs[Math.Min(i,tabs.Count-1)]);}LayoutTabs();}
  void TabResize_Down(object sender, MouseButtonEventArgs e)
  {
   resizingTabs = true;
   resizeStartY = e.GetPosition(this).Y;
   resizeStartScale = settings.TabScale;
   TabResizeGrip.CaptureMouse();
   e.Handled = true;
  }
  void TabResize_Move(object sender, MouseEventArgs e)
  {
   if (!resizingTabs || e.LeftButton != MouseButtonState.Pressed) return;
   double delta = e.GetPosition(this).Y - resizeStartY;
   settings.TabScale = Math.Clamp(resizeStartScale + delta / 40.0, 0.5, 2.0);
   TabsRow.Height = new GridLength(40 * settings.TabScale);
   LayoutTabs();
   e.Handled = true;
  }
  void TabResize_Up(object sender, MouseButtonEventArgs e)
  {
   if (!resizingTabs) return;
   resizingTabs = false;
   TabResizeGrip.ReleaseMouseCapture();
   SaveSettings();
   e.Handled = true;
  }
  void LayoutTabs(){if(tabs.Count==0)return;double avail=Math.Max(120,ActualWidth-340);double w=Math.Clamp(avail/tabs.Count-4,60,170)*settings.TabScale;foreach(var t in tabs)t.Header.Width=w;}
  void Select(BrowserTab tab){if(current!=null&&current!=tab)HideView(current);current=tab;foreach(var t in tabs)t.Header.Background=t==tab?new SolidColorBrush(Color.FromArgb(0x40,255,255,255)):Brushes.Transparent;ShowView(tab);}
  void ShowView(BrowserTab tab){if(tab.View==null){StartPage.Visibility=Visibility.Visible;}else{StartPage.Visibility=Visibility.Collapsed;tab.View.Visibility=Visibility.Visible;var c=tab.View.CoreWebView2;if(c!=null){if(c.IsSuspended)c.Resume();c.MemoryUsageTargetLevel=CoreWebView2MemoryUsageTargetLevel.Normal;}}UpdateNav();}
  void HideView(BrowserTab tab){if(tab.View==null)return;tab.View.Visibility=Visibility.Collapsed;var c=tab.View.CoreWebView2;if(c==null)return;try{c.MemoryUsageTargetLevel=CoreWebView2MemoryUsageTargetLevel.Low;_=c.TrySuspendAsync();}catch{}}
  async Task EnsureView(BrowserTab tab)
  {
   if(tab.View!=null)return;var v=new WebView2{Visibility=Visibility.Collapsed};tab.View=v;ViewHost.Children.Add(v);await v.EnsureCoreWebView2Async(env);
   var c=v.CoreWebView2;c.Settings.IsStatusBarEnabled=false;c.Settings.IsPasswordAutosaveEnabled=false;c.Settings.IsGeneralAutofillEnabled=false;
   c.SourceChanged+=(_,_)=>{if(tab==current)Omni.Text=v.Source?.ToString()??"";};c.DocumentTitleChanged+=(_,_)=>tab.TitleText.Text=c.DocumentTitle;c.HistoryChanged+=(_,_)=>{if(tab==current)UpdateNav();};c.NewWindowRequested+=(_,e)=>{e.Handled=true;NewTab(e.Uri);};
  }
  async Task Navigate(BrowserTab tab,string input)
  {
   string url=Normalize(input);await EnsureView(tab);tab.View!.CoreWebView2.Navigate(url);if(tab==current)ShowView(tab);
   if(!Uri.TryCreate(url,UriKind.Absolute,out var u)||u.Host.Contains("google."))AddHistory(input.Trim());
  }
  static string Normalize(string s){s=s.Trim();if(s.Length==0)return "about:blank";if(Uri.TryCreate(s,UriKind.Absolute,out var u)&&(u.Scheme=="http"||u.Scheme=="https"||u.Scheme=="file"||u.Scheme=="about"))return s;if(!s.Contains(' ')&&(s.Contains('.')||s.StartsWith("localhost")))return "https://"+s;return SearchUrl+Uri.EscapeDataString(s);}
  void UpdateNav(){var c=current?.View?.CoreWebView2;BackBtn.IsEnabled=c?.CanGoBack??false;FwdBtn.IsEnabled=c?.CanGoForward??false;}
  void LoadTiles(){try{if(File.Exists(TilesFile))tiles=JsonSerializer.Deserialize<List<Tile>>(File.ReadAllText(TilesFile))??new();else tiles=new(){new("YouTube","https://www.youtube.com"),new("Wikipedia","https://ru.wikipedia.org"),new("GitHub","https://github.com")};}catch{tiles=new();}}
  void SaveTiles(){try{File.WriteAllText(TilesFile,JsonSerializer.Serialize(tiles));}catch{}}
  void LoadSettings(){try{if(File.Exists(SettingsFile))settings=JsonSerializer.Deserialize<BrowserSettings>(File.ReadAllText(SettingsFile))??new();}catch{settings=new();}}
  void SaveSettings(){try{File.WriteAllText(SettingsFile,JsonSerializer.Serialize(settings));}catch{}}
  void LoadHistory(){try{if(File.Exists(HistoryFile))history=JsonSerializer.Deserialize<List<string>>(File.ReadAllText(HistoryFile))??new();}catch{history=new();}}
  void AddHistory(string value){if(string.IsNullOrWhiteSpace(value))return;history.RemoveAll(x=>x.Equals(value,StringComparison.OrdinalIgnoreCase));history.Insert(0,value);if(history.Count>30)history=history.Take(30).ToList();try{File.WriteAllText(HistoryFile,JsonSerializer.Serialize(history));}catch{}}
  void RenderTiles()
  {
   TilesPanel.Children.Clear();foreach(var t in tiles)TilesPanel.Children.Add(MakeTile(t));
   var add=new Button{Content="+",FontSize=34,Width=104*settings.TileScale,Height=104*settings.TileScale,Margin=new Thickness(8),Style=(Style)FindResource("TileBtn")};
   add.Click+=(_,_)=>{var t=AskTile();if(t!=null){tiles.Add(t);SaveTiles();RenderTiles();}};TilesPanel.Children.Add(add);
  }
  Button MakeTile(Tile t)
  {
   var letter=new TextBlock{Text=(t.Name.Length>0?char.ToUpper(t.Name[0]):'?').ToString(),FontSize=26,Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
   var icon=new Image{Width=32*settings.TileScale,Height=32*settings.TileScale};
   try{string host=new Uri(Normalize(t.Url)).Host;var bmp=new BitmapImage();bmp.BeginInit();bmp.UriSource=new Uri($"https://www.google.com/s2/favicons?domain={host}&sz=64");bmp.EndInit();icon.Source=bmp;if(!bmp.IsDownloading)letter.Visibility=Visibility.Collapsed;bmp.DownloadCompleted+=(_,_)=>letter.Visibility=Visibility.Collapsed;}catch{}
   var iconBox=new Grid{Width=44*settings.TileScale,Height=44*settings.TileScale};iconBox.Children.Add(letter);iconBox.Children.Add(icon);
   var panel=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};panel.Children.Add(iconBox);panel.Children.Add(new TextBlock{Text=t.Name,Foreground=Brushes.White,FontSize=12*settings.TileScale,Margin=new Thickness(6,6,6,0),MaxWidth=110*settings.TileScale,TextTrimming=TextTrimming.CharacterEllipsis,HorizontalAlignment=HorizontalAlignment.Center});
   var btn=new Button{Content=panel,Width=104*settings.TileScale,Height=104*settings.TileScale,Margin=new Thickness(8),Style=(Style)FindResource("TileBtn"),Tag=t,AllowDrop=true};
   btn.PreviewMouseMove+=(_,ev)=>{if(ev.LeftButton==MouseButtonState.Pressed)DragDrop.DoDragDrop(btn,t,DragDropEffects.Move);};
   btn.Drop+=(_,ev)=>{if(ev.Data.GetData(typeof(Tile)) is Tile source&&btn.Tag is Tile target&&source!=target){int from=tiles.IndexOf(source),to=tiles.IndexOf(target);if(from>=0&&to>=0){tiles.RemoveAt(from);tiles.Insert(to,source);SaveTiles();RenderTiles();}}};
   btn.Click+=(_,_)=>{if(current!=null)_=Navigate(current,t.Url);};
   var menu=new ContextMenu();var bigger=new MenuItem{Header="Увеличить"};bigger.Click+=(_,_)=>{settings.TileScale=Math.Min(4,settings.TileScale*2);SaveSettings();ApplySettings();};var smaller=new MenuItem{Header="Уменьшить"};smaller.Click+=(_,_)=>{settings.TileScale=Math.Max(.5,settings.TileScale/2);SaveSettings();ApplySettings();};var up=new MenuItem{Header="Переместить в начало"};up.Click+=(_,_)=>{tiles.Remove(t);tiles.Insert(0,t);SaveTiles();RenderTiles();};var del=new MenuItem{Header="Удалить"};del.Click+=(_,_)=>{tiles.Remove(t);SaveTiles();RenderTiles();};menu.Items.Add(bigger);menu.Items.Add(smaller);menu.Items.Add(up);menu.Items.Add(del);btn.ContextMenu=menu;return btn;
  }
  Tile? AskTile(){var w=new Window{Title="Добавить сайт",Width=340,Height=250,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,Background=new SolidColorBrush(Color.FromRgb(32,32,32)),Foreground=Brushes.White};var name=new TextBox{Height=30,Margin=new Thickness(0,0,0,12)};var url=new TextBox{Height=30,Margin=new Thickness(0,0,0,16)};Tile? result=null;var ok=new Button{Content="Добавить",Height=34,Style=(Style)FindResource("SqBtn")};ok.Click+=(_,_)=>{if(url.Text.Trim().Length==0)return;string full=Normalize(url.Text);string n=name.Text.Trim();if(n.Length==0){try{n=new Uri(full).Host.Replace("www.","");}catch{n="Сайт";}}result=new Tile(n,full);w.Close();};var sp=new StackPanel{Margin=new Thickness(18)};sp.Children.Add(new TextBlock{Text="Название"});sp.Children.Add(name);sp.Children.Add(new TextBlock{Text="Адрес сайта"});sp.Children.Add(url);sp.Children.Add(ok);w.Content=sp;w.ShowDialog();return result;}
  void ApplySettings()
  {
   RootGrid.Opacity=1;RootGrid.Background=new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(settings.Opacity/100*255,10,255),16,16,16));
   TabsRow.Height=new GridLength(40*settings.TabScale);SearchBorder.Height=38*settings.SearchScale;SearchRow.Height=new GridLength(54+Math.Max(0,settings.SearchScale-1)*38);
   if(settings.Theme=="Custom"&&File.Exists(settings.Wallpaper)){try{var b=new BitmapImage(new Uri(settings.Wallpaper));RootGrid.Background=new ImageBrush(b){Stretch=Stretch.UniformToFill,Opacity=settings.Opacity/100};}catch{}}
   else RootGrid.Background=new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(settings.Opacity/100*255,10,255),38,30,42));
   if(!string.IsNullOrWhiteSpace(settings.FontFile)&&File.Exists(settings.FontFile)){try{var glyph=new GlyphTypeface(new Uri(settings.FontFile));var fam=glyph.FamilyNames.Values.FirstOrDefault();if(!string.IsNullOrWhiteSpace(fam))this.FontFamily=new FontFamily(fam);}catch{}}
   else this.FontFamily=new FontFamily("Segoe UI");
   LayoutTabs();RenderTiles();
  }
  void Overlay_MouseDown(object s,MouseButtonEventArgs e){if(e.OriginalSource==Overlay)ClosePanel();}
  void Panel_MouseDown(object s,MouseButtonEventArgs e)=>e.Handled=true;
  void ClosePanel(){Overlay.Visibility=Visibility.Collapsed;SuggestionsPopup.IsOpen=false;}
  void ShowPanel(string page)
  {
   activePage=page;PanelContent.Children.Clear();Overlay.Visibility=Visibility.Visible;
   var heading=new TextBlock{Text=page=="settings"?"Настройки":page=="extensions"?"Расширения":"",FontSize=19,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White,Margin=new Thickness(0,0,0,14)};PanelContent.Children.Add(heading);
   if(page=="extensions"){BuildExtensions();return;}
   if(page=="settings"){var nav=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};foreach(var p in new[]{"Размер, место","Тема","Шрифт","Прозрачность"}){var b=new Button{Content=p,Margin=new Thickness(2),Padding=new Thickness(8,7,8,7),Style=(Style)FindResource("SqBtn"),FontSize=11};b.Click+=(_,_)=>ShowSettingsPage(p);nav.Children.Add(b);}PanelContent.Children.Add(nav);ShowSettingsPage("Размер, место");}
  }
  void ShowSettingsPage(string page)
  {
   // Keep the panel, but replace its page body.
   PanelContent.Children.Clear();var title=new TextBlock{Text="Настройки · "+page,FontSize=18,Foreground=Brushes.White,Margin=new Thickness(0,0,0,12)};PanelContent.Children.Add(title);
   var nav=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,14)};foreach(var p in new[]{"Размер, место","Тема","Шрифт","Прозрачность"}){var b=new Button{Content=p,Margin=new Thickness(2),Padding=new Thickness(8,7,8,7),Style=(Style)FindResource("SqBtn"),FontSize=11};b.Click+=(_,_)=>ShowSettingsPage(p);nav.Children.Add(b);}PanelContent.Children.Add(nav);
   void AddLabel(string s){PanelContent.Children.Add(new TextBlock{Text=s,Foreground=Brushes.White,Margin=new Thickness(2,10,2,4)});}
   void AddSlider(string label,double value,double min,double max,Action<double> changed){AddLabel(label+" · "+value.ToString("0.##"));var sl=new Slider{Minimum=min,Maximum=max,Value=value,Margin=new Thickness(4,2,4,8)};sl.ValueChanged+=(_,e)=>{changed(e.NewValue);((TextBlock)((StackPanel)sl.Parent).Children[0]).Text=label+" · "+e.NewValue.ToString("0.##");};var holder=new StackPanel();holder.Children.Add(new TextBlock{Text=label+" · "+value.ToString("0.##"),Foreground=Brushes.White});holder.Children.Add(sl);PanelContent.Children.Add(holder);}
   if(page=="Размер, место")
   {
    AddSlider("Размер вкладок (до ×2)",settings.TabScale,0.5,2,v=>{settings.TabScale=v;LayoutTabs();});
    AddSlider("Высота панели поиска (только вниз)",settings.SearchScale,1,2,v=>{settings.SearchScale=v;SearchBorder.Height=38*v;SearchRow.Height=new GridLength(54+38*(v-1));});
    AddSlider("Размер иконок сайтов (×0,5 — ×4)",settings.TileScale,.5,4,v=>{settings.TileScale=v;RenderTiles();});
   }
   else if(page=="Тема")
   {
    var def=new RadioButton{Content="Default — полупрозрачная",Foreground=Brushes.White,IsChecked=settings.Theme=="Default",Margin=new Thickness(4,8,4,8)};var custom=new RadioButton{Content="Custom — обои с устройства",Foreground=Brushes.White,IsChecked=settings.Theme=="Custom",Margin=new Thickness(4,8,4,8)};
    def.Checked+=(_,_)=>{settings.Theme="Default";};custom.Checked+=(_,_)=>{var d=new OpenFileDialog{Filter="Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.webp"};if(d.ShowDialog()==true){settings.Wallpaper=d.FileName;settings.Theme="Custom";}else custom.IsChecked=false;};PanelContent.Children.Add(def);PanelContent.Children.Add(custom);
   }
   else if(page=="Шрифт")
   {
    var def=new RadioButton{Content="Default",Foreground=Brushes.White,IsChecked=string.IsNullOrEmpty(settings.FontFile),Margin=new Thickness(4,8,4,8)};var custom=new RadioButton{Content="Custom — выбрать TTF/OTF",Foreground=Brushes.White,IsChecked=!string.IsNullOrEmpty(settings.FontFile),Margin=new Thickness(4,8,4,8)};
    def.Checked+=(_,_)=>settings.FontFile="";custom.Checked+=(_,_)=>{var d=new OpenFileDialog{Filter="Файлы шрифтов|*.ttf;*.otf"};if(d.ShowDialog()==true)settings.FontFile=d.FileName;else custom.IsChecked=false;};PanelContent.Children.Add(def);PanelContent.Children.Add(custom);
   }
   else if(page=="Прозрачность")AddSlider("Прозрачность интерфейса (5–75%)",settings.Opacity,5,75,v=>{settings.Opacity=v;ApplySettings();});
   var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,18,0,0)};
   var cancel=new Button{Content="Отмена",Padding=new Thickness(14,8,14,8),Margin=new Thickness(4),Style=(Style)FindResource("SqBtn")};cancel.Click+=(_,_)=>{LoadSettings();ApplySettings();ClosePanel();};
   var save=new Button{Content="Сохранить",Padding=new Thickness(14,8,14,8),Margin=new Thickness(4),Style=(Style)FindResource("SqBtn")};save.Click+=(_,_)=>{SaveSettings();ApplySettings();ClosePanel();};
   buttons.Children.Add(cancel);buttons.Children.Add(save);PanelContent.Children.Add(buttons);
  }
  async void BuildExtensions()
  {
   if(current!=null) await EnsureView(current);
   var note=new TextBlock{Text="Устанавливайте распакованные расширения Chrome (папка расширения).",Foreground=Brushes.LightGray,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};PanelContent.Children.Add(note);
   var add=new Button{Content="＋ Добавить расширение",Padding=new Thickness(12,9,12,9),Style=(Style)FindResource("SqBtn"),Margin=new Thickness(0,0,0,10)};add.Click+=async(_,_)=>{var d=new OpenFileDialog{Title="Выберите manifest.json расширения",Filter="manifest.json|manifest.json"};if(d.ShowDialog()!=true)return;try{var profile=current?.View?.CoreWebView2?.Profile;if(profile==null){MessageBox.Show("Сначала откройте страницу, чтобы запустить WebView2.");return;}var method=profile.GetType().GetMethod("AddBrowserExtensionAsync");if(method==null){MessageBox.Show("Обновите WebView2 Runtime для поддержки расширений.");return;}var task=(Task)method.Invoke(profile,new object[]{Path.GetDirectoryName(d.FileName)!})!;await task;MessageBox.Show("Расширение добавлено. Перезапустите браузер, если оно не появилось.");ShowPanel("extensions");}catch(Exception ex){MessageBox.Show("Не удалось добавить расширение: "+ex.GetBaseException().Message);}};PanelContent.Children.Add(add);
   try{var profile=current?.View?.CoreWebView2?.Profile;if(profile!=null){var m=profile.GetType().GetMethod("GetBrowserExtensionsAsync");if(m!=null){var task=(Task)m.Invoke(profile,null)!;await task;var result=task.GetType().GetProperty("Result")?.GetValue(task) as System.Collections.IEnumerable;if(result!=null)foreach(var ext in result){var type=ext!.GetType();string name=type.GetProperty("Name")?.GetValue(ext)?.ToString()??"Расширение";bool enabled=(bool?)type.GetProperty("IsEnabled")?.GetValue(ext)??true;var check=new CheckBox{Content=name,IsChecked=enabled,Foreground=Brushes.White,Margin=new Thickness(4,6,4,6)};check.Checked+=(_,_)=>SetExtensionEnabled(ext,true);check.Unchecked+=(_,_)=>SetExtensionEnabled(ext,false);PanelContent.Children.Add(check);}}}}catch{}
  }
  static void SetExtensionEnabled(object extension,bool enabled){try{extension.GetType().GetProperty("IsEnabled")?.SetValue(extension,enabled);}catch{}}
  void Settings_Click(object s,RoutedEventArgs e)=>ShowPanel("settings");
  void Extensions_Click(object s,RoutedEventArgs e)=>ShowPanel("extensions");
  void NewTab_Click(object s,RoutedEventArgs e)=>NewTab();
  void Min_Click(object s,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
  void Max_Click(object s,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
  void Close_Click(object s,RoutedEventArgs e)=>Close();
  void Back_Click(object s,RoutedEventArgs e){if(current?.View?.CoreWebView2?.CanGoBack==true)current.View.CoreWebView2.GoBack();}
  void Fwd_Click(object s,RoutedEventArgs e){if(current?.View?.CoreWebView2?.CanGoForward==true)current.View.CoreWebView2.GoForward();}
  void Reload_Click(object s,RoutedEventArgs e)=>current?.View?.CoreWebView2?.Reload();
  void Omni_TextChanged(object s,TextChangedEventArgs e)
  {
   OmniHint.Visibility=string.IsNullOrEmpty(Omni.Text)?Visibility.Visible:Visibility.Collapsed;
   SuggestionsList.Children.Clear();if(Omni.IsKeyboardFocusWithin&&Omni.Text.Length>0){foreach(var item in history.Where(x=>x.StartsWith(Omni.Text,StringComparison.OrdinalIgnoreCase)||x.Contains(Omni.Text,StringComparison.OrdinalIgnoreCase)).Take(6)){var b=new Button{Content=item,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,7,10,7),Background=Brushes.Transparent,Foreground=Brushes.White,BorderThickness=new Thickness(0)};b.Click+=(_,_)=>{Omni.Text=item;SuggestionsPopup.IsOpen=false;if(current!=null)_=Navigate(current,item);};SuggestionsList.Children.Add(b);}SuggestionsPopup.IsOpen=SuggestionsList.Children.Count>0;}else SuggestionsPopup.IsOpen=false;
  }
  void Omni_GotFocus(object s,KeyboardFocusChangedEventArgs e)=>Omni.SelectAll();
  void Omni_KeyDown(object s,KeyEventArgs e){if(e.Key==Key.Enter&&current!=null&&Omni.Text.Trim().Length>0){SuggestionsPopup.IsOpen=false;AddHistory(Omni.Text.Trim());_=Navigate(current,Omni.Text);e.Handled=true;}else if(e.Key==Key.Down&&SuggestionsList.Children.Count>0){(SuggestionsList.Children[0] as Button)?.Focus();e.Handled=true;}}
  void Window_PreviewKeyDown(object s,KeyEventArgs e){if(Keyboard.Modifiers==ModifierKeys.Control){if(e.Key==Key.T){NewTab();e.Handled=true;}else if(e.Key==Key.W&&current!=null){CloseTab(current);e.Handled=true;}else if(e.Key==Key.L){Omni.Focus();e.Handled=true;}else if(e.Key==Key.R){Reload_Click(s,e);e.Handled=true;}}else if(e.Key==Key.F5){Reload_Click(s,e);e.Handled=true;}}
 }
}