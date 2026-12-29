using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("StillBlend")]
[assembly: AssemblyProduct("StillBlend Photo Editor")]
[assembly: AssemblyVersion("1.0.0.0")]
namespace StillBlend {
 internal class Studio {
    [STAThread] public static void Main(string[] args) {
        try {
            var app=new Application();
            var ui=new Studio();
            ui.Win.Loaded+=(s,e)=>{ if(args.Length==1 && File.Exists(args[0])) ui.LoadFrom(args[0],false); };
            app.Run(ui.Win);
        } catch(Exception e) { MessageBox.Show(e.GetBaseException().Message,"StillBlend",MessageBoxButton.OK,MessageBoxImage.Error); }
    }
    public readonly Window Win;
    T F<T>(string name) where T:class {return (T)Win.FindName(name);}
    Button B(string name){return F<Button>(name);}
    TextBlock T(string name){return F<TextBlock>(name);}
    void Click(string name, Action act){B(name).Click+=(s,e)=>act();}
    static Brush ColorOf(string c){return (Brush)new BrushConverter().ConvertFromString(c);}
    void Select(Button b,bool active,bool dim=false){
        b.Background=ColorOf(active?"#463461":(dim?"Transparent":"#2B2B34"));
        b.Foreground=ColorOf(active?"#E8DBFF":"#CCC9D6");
        b.BorderBrush=ColorOf(active?"#8360BA":"Transparent");
    }
    const string Formats="Fotos|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp;*.webp|Alle Dateien|*.*";
    internal string engine=Renderer.FindPlayer();
    internal Photo original,neural;
    Photo miniO,miniN;
    string file="",imported="",preset="standard",computed="";
    int view,revision;
    internal bool busy;
    string approvedEngine;
    bool typing,drag,sliding,fitted=true,ending,peek;
    double zoom=1,ox,oy,split=.5;
    Point prev;
    readonly Image before,after;
    readonly Grid area,handle;
    readonly Slider slider;
    readonly TextBox entry;
    readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(105)};
    readonly DispatcherTimer clock=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
    readonly Stopwatch runtime=new Stopwatch();
    string stage="";
    CancellationTokenSource job,preview;
    int Value {get {return (int)Math.Round(slider.Value);}}
    double Screen {get {var source=PresentationSource.FromVisual(Win); return source==null?1:source.CompositionTarget.TransformToDevice.M11;}}
    internal Studio() {
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Studio.xaml")) Win=(Window)XamlReader.Load(stream);
        var bounds=SystemParameters.WorkArea;
        Win.MinHeight=Math.Min(Win.MinHeight,bounds.Height);
        Win.MinWidth=Math.Min(Win.MinWidth,bounds.Width);
        Win.Width=Math.Min(Win.Width,bounds.Width*.96);
        Win.Height=Math.Min(Win.Height,bounds.Height*.96);
        if(bounds.Height<700 || bounds.Width<950) Win.WindowState=WindowState.Maximized;
        before=F<Image>("Before"); after=F<Image>("After"); area=F<Grid>("Viewport"); handle=F<Grid>("Handle");
        slider=F<Slider>("Mix"); entry=F<TextBox>("MixEntry");
        Click("Open",()=>Pick(false)); Click("Choose",()=>Pick(false)); Click("Import",()=>Pick(true));
        Click("Save",Save); Click("Render",Run); Click("Locate",Locate);
        Click("Stop",()=>{ if(job!=null) {job.Cancel(); B("Stop").IsEnabled=false; T("TaskLabel").Text="Berechnung wird abgebrochen …";}});
        Click("Fit",Fit); Click("One",()=>ZoomAt(1.0/Screen,Center()));
        Click("Plus",()=>ZoomAt(zoom*1.35,Center())); Click("Minus",()=>ZoomAt(zoom/1.35,Center()));
        Click("ViewOriginal",()=>View(0)); Click("ViewSplit",()=>View(1)); Click("ViewMix",()=>View(2));
        Click("Reset",()=>SetValue(50));
        foreach(Button b in F<UniformGrid>("Profiles").Children) b.Click+=(s,e)=>Profile((string)b.Tag);
        foreach(Button b in F<UniformGrid>("Quicks").Children) b.Click+=(s,e)=>SetValue(int.Parse((string)b.Tag));
        F<Grid>("Empty").MouseLeftButtonDown+=(s,e)=>{ if(!busy && !B("Choose").IsMouseOver){e.Handled=true; Pick(false);} };
        Win.PreviewDragOver+=(s,e)=>{e.Effects=(!busy && e.Data.GetDataPresent(DataFormats.FileDrop))?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        Win.Drop+=(s,e)=>{ var paths=e.Data.GetData(DataFormats.FileDrop) as string[]; if(paths!=null && paths.Length>0 && !busy) LoadFrom(paths[0],false); };
        slider.ValueChanged+=(s,e)=>Changed();
        slider.PreviewMouseDown+=(s,e)=>{if(!slider.IsKeyboardFocused) slider.Focus();};
        entry.PreviewTextInput+=(s,e)=>{foreach(char d in e.Text)if(d<'0'||d>'9')e.Handled=true;};
        entry.TextChanged+=(s,e)=>{int val; if(typing || !entry.IsKeyboardFocused || entry.Text.Length==0) return;
            if(!int.TryParse(entry.Text,out val)){SetValue(Value);return;}
            if(val>200 || val<0){SetValue(Math.Max(0,Math.Min(200,val)));return;}
            typing=true;slider.Value=val;typing=false;};
        entry.LostKeyboardFocus+=(s,e)=>SetValue(Value);
        entry.GotKeyboardFocus+=(s,e)=>entry.Dispatcher.BeginInvoke(new Action(()=>entry.SelectAll()));
        entry.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Enter || e.Key==Key.Escape){area.Focus();e.Handled=true;}};
        timer.Tick+=(s,e)=>{timer.Stop();ShowMix(false);};
        clock.Tick+=(s,e)=>{if(job!=null && !job.IsCancellationRequested)
            T("TaskLabel").Text=stage+"   ·   "+(int)runtime.Elapsed.TotalSeconds+" s";};
        Win.PreviewKeyDown+=KeyDown;
        Win.PreviewKeyUp+=(s,e)=>{if(e.Key==Key.Space && peek){peek=false;Layout();e.Handled=true;}};
        Win.Deactivated+=(s,e)=>{peek=false;Layout();};
        area.SizeChanged+=(s,e)=>Layout();
        area.MouseWheel+=(s,e)=>{ZoomAt(zoom*(e.Delta>0?1.18:1/1.18),e.GetPosition(area));e.Handled=true;};
        area.MouseLeftButtonDown+=(s,e)=>{
            if(original==null) return;
            area.Focus();
            if(e.ClickCount==2){Fit();return;}
            prev=e.GetPosition(area);
            sliding=view==1 && Math.Abs(prev.X-split*area.ActualWidth)<25;
            drag=true;area.CaptureMouse();e.Handled=true;
        };
        area.MouseMove+=(s,e)=>{
            Point pt=e.GetPosition(area);
            bool line=view==1 && Math.Abs(pt.X-split*area.ActualWidth)<25;
            area.Cursor=(drag?sliding:line)?Cursors.SizeWE:(fitted?Cursors.Arrow:Cursors.Hand);
            if(!drag) return;
            if(sliding) split=Math.Max(.02,Math.Min(.98,pt.X/Math.Max(1,area.ActualWidth)));
            else {ox+=pt.X-prev.X;oy+=pt.Y-prev.Y;}
            prev=pt;Layout();
        };
        area.MouseLeftButtonUp+=(s,e)=>{drag=false;area.ReleaseMouseCapture();};
        area.LostMouseCapture+=(s,e)=>drag=false;
        Win.Closing+=(s,e)=>{
            if(busy) {e.Cancel=true;ending=true;if(job!=null) job.Cancel();return;}
            ending=true;StopPreview();
        };
        Profile("standard"); View(0); Changed(); Update();
    }
    void KeyDown(object sender,KeyEventArgs e) {
        bool ctrl=(Keyboard.Modifiers & ModifierKeys.Control)!=0;
        if(e.Key==Key.Escape && job!=null){job.Cancel();e.Handled=true;return;}
        if(busy) return;
        if(ctrl && e.Key==Key.O) {Pick(false);e.Handled=true;}
        if(ctrl && e.Key==Key.S) {Save();e.Handled=true;}
        if(original==null || entry.IsKeyboardFocused || ctrl) return;
        if(e.Key==Key.Space && neural!=null) {peek=true;Layout();e.Handled=true;}
        if(e.Key==Key.F) Fit();
        if(e.Key==Key.C && neural!=null) View(view==1?2:1);
    }
    void Profile(string key) {
        preset=key;
        foreach(Button b in F<UniformGrid>("Profiles").Children) Select(b,(string)b.Tag==key);
        if(neural!=null) Say(computed!=key?"Neues Profil gewählt. Bis zur Berechnung bleibt der bisherige Mix erhalten.":"Das berechnete Profil ist aktiv.");
        Update();
    }
    internal void Update(){
        bool linked=Renderer.IsPlayer(engine),loaded=original!=null,ready=neural!=null;
        T("PlayerLabel").Text=linked?"Player verbunden":"Player wählen";
        B("Locate").ToolTip=linked?engine+"\nKlicken, um den Player zu wechseln.":"DLSSVideoPlayer.exe wählen";
        F<System.Windows.Shapes.Ellipse>("Light").Fill=ColorOf(linked?"#66DFB5":"#FFD493");
        foreach(string id in new[]{"Open","Choose","Locate"}) B(id).IsEnabled=!busy;
        B("Save").IsEnabled=!busy && ready;
        B("Render").IsEnabled=!busy && loaded;
        B("Render").Content=!linked?"Player verbinden …":(ready?"Neu berechnen":"DLSS berechnen");
        B("Import").IsEnabled=!busy && loaded;
        F<Grid>("Empty").Visibility=loaded?Visibility.Collapsed:Visibility.Visible;
        F<UniformGrid>("Profiles").IsEnabled=!busy;
        F<StackPanel>("ZoomTools").IsEnabled=loaded;
        B("ViewOriginal").IsEnabled=loaded;
        B("ViewMix").IsEnabled=B("ViewSplit").IsEnabled=ready;
        slider.IsEnabled=entry.IsEnabled=B("Reset").IsEnabled=F<UniformGrid>("Quicks").IsEnabled=!busy;
        T("Dims").Text=loaded?original.W+" × "+original.H+" px":"Originalgröße";
        T("Filename").Text=loaded?Path.GetFileName(file):"Fotoeditor";
        T("Filename").ToolTip=loaded?file:null;
        T("State").Text=ready?(String.IsNullOrEmpty(imported)?"DLSS 5  ·  "+ProfileName(computed):"Geladene Ebene"):"Lokal auf diesem PC";
        OutputInfo();
    }
    string ProfileName(string id){
        switch(id){case "detail-only":return "Nur Details";case "gentle":return "Sanft";case "strong":return "Stark";default:return "Standard";}
    }
    void OutputInfo(){
        T("OutText").Text=original==null?"PNG oder JPEG in Originalgröße":String.Format("{0} × {1} px   ·   {2} % Mix",original.W,original.H,Value);
    }
    void Say(string msg){ T("Message").Text=msg; T("Message").ToolTip=msg; }
    void Fail(Exception ex){
        if(ending) return;
        Say("Vorgang fehlgeschlagen.");
        MessageBox.Show(Win,ex.GetBaseException().Message,"StillBlend",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    void Start(string label,bool canStop) {
        busy=true;StopPreview();
        T("TaskLabel").Text=label;
        F<Border>("Working").Visibility=Visibility.Visible;
        B("Stop").Visibility=canStop?Visibility.Visible:Visibility.Collapsed;
        B("Stop").IsEnabled=canStop;
        if(canStop){job=new CancellationTokenSource();stage=label;runtime.Restart();clock.Start();}
        Update();
    }
    void Finish(){
        clock.Stop();runtime.Stop();
        busy=false;
        if(job!=null){job.Dispose();job=null;}
        F<Border>("Working").Visibility=Visibility.Collapsed;
        Update();
        if(ending){Win.Close();return;}
        if(neural!=null) ShowMix(false);
    }
    void Locate(){
        var dialog=new OpenFileDialog{Title="DLSS 5 Video Player verbinden",Filter="DLSSVideoPlayer.exe|DLSSVideoPlayer.exe",CheckFileExists=true};
        if(!String.IsNullOrEmpty(engine)) dialog.InitialDirectory=Path.GetDirectoryName(engine);
        if(dialog.ShowDialog(Win)==true) {
            if(!Renderer.IsPlayer(dialog.FileName)){Fail(new Exception("Bitte die DLSSVideoPlayer.exe im vollständigen Paket mit neural-runtime auswählen."));return;}
            engine=dialog.FileName;Update();Say("Player verbunden. Die Berechnung läuft lokal.");
        }
    }
    void Pick(bool second){
        if(busy || (second && original==null))return;
        var dialog=new OpenFileDialog{Title=second?"Passendes DLSS-Ergebnis auswählen":"Foto öffnen",Filter=Formats,CheckFileExists=true};
        if(second) dialog.InitialDirectory=Path.GetDirectoryName(file);
        if(dialog.ShowDialog(Win)==true) LoadFrom(dialog.FileName,second);
    }
    async void LoadFrom(string path,bool second){
        if(busy) return;
        Start("Foto wird geöffnet …",false);
        try{
            if(second && string.Equals(path,file,StringComparison.OrdinalIgnoreCase)) throw new IOException("Bitte das berechnete Foto wählen. Das Original ist bereits geöffnet.");
            var incoming=await Task.Run(()=>Photo.Load(path));
            if(second) original.Check(incoming);
            Photo small=await Task.Run(()=>incoming.Small());
            if(second) {
                imported=path;computed="";neural=incoming;miniN=small;View(2);
                Say("Ergebnis geladen. Leertaste für das Original gedrückt halten.");
            } else {
                var img=await Task.Run(()=>incoming.Image());
                file=path;original=incoming;miniO=small;miniN=neural=null;computed=imported="";
                before.Source=img;after.Source=null;
                split=.5;View(0);Fit();
                Say("Profil wählen und DLSS berechnen oder ein passendes DLSS-Bild laden.");
            }
        } catch(Exception ex){Fail(ex);} finally{Finish();}
    }
    internal static Photo Calculate(Photo o,string player,string profile,CancellationToken cancel,Action<string> progress){
        string temp=Path.Combine(Path.GetTempPath(),"StillBlend-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string src=Path.Combine(temp,"Foto.png"),dst=Path.Combine(temp,"DLSS.png");
        try {
            o.Write(src);cancel.ThrowIfCancellationRequested();
            Renderer.Render(player,src,dst,profile,"",cancel,progress);
            cancel.ThrowIfCancellationRequested();
            Photo result=Photo.Load(dst); o.Check(result);return result;
        } finally {
            try{File.Delete(src);}catch{}
            try{File.Delete(dst);}catch{}
            try{Directory.Delete(temp,false);}catch{}
        }
    }
    async void Run(){
        if(busy || original==null) return;
        if(!Renderer.IsPlayer(engine)){Locate();if(!Renderer.IsPlayer(engine))return;}
        if(!String.Equals(approvedEngine,engine,StringComparison.OrdinalIgnoreCase)){
            var confirm=MessageBox.Show(Win,"Diesen lokalen Player für die Berechnung verwenden?\n\n"+engine+
                "\n\nNur bestätigen, wenn du das Paket kennst. Über den Player-Button kannst du eine andere Datei wählen.",
                "StillBlend",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No);
            if(confirm!=MessageBoxResult.Yes) return;
            approvedEngine=engine;
        }
        Start("Foto wird für DLSS vorbereitet …",true);
        var current=job; var token=current.Token;
        try{
            var result=await Task.Run(()=>Calculate(original,engine,preset,token,
                msg=>Win.Dispatcher.BeginInvoke(new Action(()=>{if(current==job && !token.IsCancellationRequested){stage=msg;T("TaskLabel").Text=msg;}}))));
            Photo small=await Task.Run(()=>result.Small());
            token.ThrowIfCancellationRequested();
            neural=result;miniN=small;computed=preset;imported="";
            View(2);
            Say("Mix einstellen und exportieren. Leertaste halten für das Original.");
        }catch(OperationCanceledException){Say("Berechnung abgebrochen.");}catch(Exception ex){Fail(ex);}
        finally{Finish();}
    }
    async void Save(){
        if(busy || neural==null) return;
        int percent=Value;
        var d=new SaveFileDialog{Title="Mix in Originalgröße speichern", Filter="PNG · Verlustfrei|*.png|JPEG · Qualität 96|*.jpg;*.jpeg",
            FileName=Path.GetFileNameWithoutExtension(file)+"-Mix-"+percent, InitialDirectory=Path.GetDirectoryName(file),
            AddExtension=true,OverwritePrompt=true,CheckPathExists=true};
        if(d.ShowDialog(Win)!=true)return;
        string dest=d.FileName;
        Start("Mix wird in Originalgröße gespeichert …",false);
        try{
            await Task.Run(()=>original.Mix(neural,percent,CancellationToken.None).Export(dest,file,imported));
            Say("Gespeichert mit "+percent+" % Mix   ·   "+dest);
        }catch(Exception ex){Fail(ex);}finally{Finish();}
    }
    void SetValue(int v){
        slider.Value=v;typing=true;entry.Text=Value.ToString();typing=false;
        if(neural!=null && view==0) View(2);
    }
    void Changed(){
        if(!typing){typing=true;entry.Text=Value.ToString();typing=false;}
        foreach(Button b in F<UniformGrid>("Quicks").Children) Select(b,int.Parse((string)b.Tag)==Value);
        T("MixInfo").Text=Value==0?"Nur das Original":Value==100?"Volles DLSS-Ergebnis":Value>100?"Verstärkt die Helligkeitsänderung von DLSS.":Value+" % DLSS und "+(100-Value)+" % Original";
        OutputInfo();
        if(neural==null || busy) return;
        if(view==0)View(2);
        timer.Stop();
        if(miniO!=original) {ShowMix(true);timer.Start();} else ShowMix(false);
    }
    void StopPreview(){timer.Stop();++revision;if(preview!=null){preview.Cancel();preview=null;}}
    async void ShowMix(bool small) {
        if(neural==null || busy || ending) return;
        StopPreview();
        int id=revision,percent=Value;
        var local=preview=new CancellationTokenSource();
        var token=local.Token;
        Photo a=small?miniO:original,b=small?miniN:neural;
        try{
            var bitmap=await Task.Run(()=>{var p=a.Mix(b,percent,token);token.ThrowIfCancellationRequested();return p.Image();},token);
            if(id==revision){after.Source=bitmap;Layout();}
        }catch(OperationCanceledException){} catch(Exception ex){if(id==revision)Fail(ex);}
        finally{if(preview==local)preview=null;local.Dispose();}
    }
    void View(int mode){
        view=mode;Select(B("ViewOriginal"),view==0,true); Select(B("ViewSplit"),view==1,true); Select(B("ViewMix"),view==2,true);
        Layout();
    }
    Point Center(){return new Point(area.ActualWidth/2,area.ActualHeight/2);}
    void Fit(){fitted=true;ox=oy=0;Layout();}
    void ZoomAt(double z,Point around){
        if(original==null || zoom<=0)return;
        Point c=Center();
        double min=Math.Min(area.ActualWidth/original.W,area.ActualHeight/original.H);
        z=Math.Max(Math.Min(.05,min),Math.Min(Math.Max(min,12),z));
        ox=around.X-c.X-(around.X-c.X-ox)*z/zoom;
        oy=around.Y-c.Y-(around.Y-c.Y-oy)*z/zoom;
        fitted=false;zoom=z;Layout();
    }
    void Layout(){
        double w=area.ActualWidth,h=area.ActualHeight;
        if(original==null || w<=0 || h<=0) return;
        if(fitted) zoom=Math.Min(w/original.W,h/original.H);
        double iw=original.W*zoom,ih=original.H*zoom;
        double mx=Math.Max(0,(iw-w)/2),my=Math.Max(0,(ih-h)/2);
        ox=Math.Max(-mx,Math.Min(mx,ox));oy=Math.Max(-my,Math.Min(my,oy));
        double left=(w-iw)/2+ox,top=(h-ih)/2+oy;
        foreach(Image img in new[]{after,before}){
            img.Width=iw;img.Height=ih;img.Stretch=Stretch.Fill;
            Canvas.SetLeft(img,left);Canvas.SetTop(img,top);
        }
        int mode=(peek || after.Source==null)?0:view;
        before.Visibility=mode==2?Visibility.Collapsed:Visibility.Visible;
        after.Visibility=mode==0?Visibility.Collapsed:Visibility.Visible;
        double cut=split*w;
        before.Clip=mode==1?new RectangleGeometry(new Rect(0,0,Math.Max(0,cut-left),ih)):null;
        handle.Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        handle.Height=Math.Min(h,ih);Canvas.SetTop(handle,Math.Max(0,top));Canvas.SetLeft(handle,cut-19);
        T("ZoomText").Text=(100*zoom*Screen).ToString("0.#")+" %";
    }
 }
}
