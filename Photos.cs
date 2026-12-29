using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StillBlend {
    // All buffers are unassociated 8-bit BGRA, interpreted as sRGB. No hidden file handles.
    internal sealed class Photo {
        public readonly int W,H;
        public readonly byte[] Pixels;
        public readonly double DpiX,DpiY;
        public Photo(int w,int h,byte[] pixels,double dx=96,double dy=96) {
            W=w; H=h; Pixels=pixels; DpiX=dx; DpiY=dy;
        }
        static double Dpi(double v) { return v>=1 && v<=24000?v:96; }
        static int Orientation(BitmapFrame src) {
            try {
                BitmapMetadata meta=src.Metadata as BitmapMetadata;
                if(meta!=null) foreach(string key in new[]{"/app1/ifd/{ushort=274}","/ifd/{ushort=274}","/eXIf/ifd/{ushort=274}"}) {
                    try { object v=meta.GetQuery(key); if(v!=null) return Convert.ToInt32(v); } catch{}
                }
            } catch {}
            return 1;
        }
        public static Photo Load(string path) {
            using(var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                BitmapFrame frame;
                try {
                    var dec=BitmapDecoder.Create(f,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnDemand);
                    if(dec.Frames.Count!=1) throw new InvalidDataException("Bitte ein einzelnes Foto öffnen. Animationen und mehrseitige Dateien werden nicht unterstützt.");
                    frame=dec.Frames[0];
                } catch(NotSupportedException) {
                    throw new InvalidDataException("Windows kann diese Datei nicht lesen. Bitte als PNG oder JPEG öffnen. Für WebP muss der Windows-WebP-Codec installiert sein.");
                }
                int w=frame.PixelWidth,h=frame.PixelHeight;
                if((long)w*h>80000000 || w<1 || h<1) throw new InvalidDataException("Bitte ein Foto mit höchstens 80 Megapixeln wählen.");
                int orientation=Orientation(frame);
                double dx=Dpi(frame.DpiX),dy=Dpi(frame.DpiY);
                BitmapSource src=frame;
                // WIC transforms tagged photos to the sRGB working space, before either branch.
                try {
                    var contexts=frame.ColorContexts;
                    if(contexts!=null && contexts.Count>0 && contexts[0]!=null)
                        src=new ColorConvertedBitmap(frame,contexts[0],new ColorContext(PixelFormats.Bgra32),PixelFormats.Bgra32);
                } catch(NotSupportedException) {} catch(ArgumentException) {} catch(FileFormatException) {}
                if(src.Format!=PixelFormats.Bgra32) src=new FormatConvertedBitmap(src,PixelFormats.Bgra32,null,0);
                byte[] p=new byte[checked(w*h*4)];
                src.CopyPixels(p,w*4,0);
                if(orientation<2 || orientation>8) return new Photo(w,h,p,dx,dy);
                bool swap=orientation>=5; int ow=swap?h:w,oh=swap?w:h;
                byte[] turned=new byte[p.Length];
                Parallel.For(0,h,delegate(int y){
                    for(int x=0;x<w;x++){
                        int tx=swap?y:x,ty=swap?x:y;
                        if(orientation==2 || orientation==3 || orientation==6 || orientation==7) tx=ow-1-tx;
                        if(orientation==3 || orientation==4 || orientation==7 || orientation==8) ty=oh-1-ty;
                        int i=(y*w+x)*4,j=(ty*ow+tx)*4;
                        turned[j]=p[i]; turned[j+1]=p[i+1]; turned[j+2]=p[i+2]; turned[j+3]=p[i+3];
                    }
                });
                return new Photo(ow,oh,turned,swap?dy:dx,swap?dx:dy);
            }
        }
        public void Check(Photo other) {
            if(other==null || W!=other.W || H!=other.H)
                throw new InvalidDataException(String.Format("Das Ergebnis muss genau {0} × {1} Pixel groß sein. Beim Player-Export „Super Resolution“ ausschalten.",W,H));
        }
        public BitmapSource Image(bool keepDpi=false) {
            BitmapSource b=BitmapSource.Create(W,H,keepDpi?DpiX:96,keepDpi?DpiY:96,PixelFormats.Bgra32,null,Pixels,W*4);
            b.Freeze(); return b;
        }
        public Photo Small() {
            if(Math.Max(W,H)<=1300) return this;
            double scale=1300.0/Math.Max(W,H);
            var scaled=new TransformedBitmap(Image(),new ScaleTransform(scale,scale));
            int w=scaled.PixelWidth,h=scaled.PixelHeight;
            var tmp=new byte[w*h*4];
            BitmapSource b=scaled;
            if(b.Format!=PixelFormats.Bgra32) b=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);
            b.CopyPixels(tmp,w*4,0); return new Photo(w,h,tmp);
        }
        public void Write(string file,bool jpeg=false) {
            BitmapEncoder enc;
            BitmapSource src=Image(true);
            if(jpeg) {
                var j=new JpegBitmapEncoder(); j.QualityLevel=96; enc=j;
                for(int i=3;i<Pixels.Length;i+=4) if(Pixels[i]!=255)
                    throw new InvalidDataException("Dieses Foto enthält Transparenz. Bitte als PNG speichern.");
                src=new FormatConvertedBitmap(src,PixelFormats.Bgr24,null,0);
            } else enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) enc.Save(f);
        }
        public void Export(string file,string source,string imported) {
            foreach(var path in new[]{source,imported}) if(!String.IsNullOrEmpty(path) && String.Equals(Path.GetFullPath(path),Path.GetFullPath(file),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Das Original und das geladene Ergebnis bleiben erhalten. Bitte einen anderen Namen wählen.");
            var ext=Path.GetExtension(file).ToLowerInvariant();
            if(ext!=".png" && ext!=".jpg" && ext!=".jpeg") throw new IOException("Bitte PNG oder JPG als Dateiendung verwenden.");
            string tmp=Path.Combine(Path.GetDirectoryName(file),".stillblend-"+Guid.NewGuid().ToString("N")+".tmp");
            try {
                Write(tmp,ext!=".png");
                if(File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
            } finally {try {File.Delete(tmp);}catch{}}
        }
        static readonly double[] lin = new double[256];
        static readonly byte[] toByte = new byte[262145];
        static Photo(){
            for(int i=0;i<256;i++){
                double v=i/255.0; lin[i]=v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);
            }
            for(int i=0;i<toByte.Length;i++) toByte[i]=Encode(i/262144.0);
        }
        static byte Encode(double v) {
            double code=v<=.0031308?12.92*v:1.055*Math.Pow(v,1.0/2.4)-.055;
            return (byte)Math.Max(0,Math.Min(255,(int)(255*code+.5)));
        }
        static byte Lookup(double v){return toByte[Math.Min(262144,(int)(v*262144+.5))];}
        // Same presentation curve as the v0.30 player: linear interpolation, then luma-ratio extension.
        public Photo Mix(Photo n,int amount,CancellationToken cancel) {
            Check(n);
            if(amount<0 || amount>200) throw new ArgumentOutOfRangeException("amount");
            if(amount==0) return this;
            double k=amount/100.0;
            byte[] dst=new byte[Pixels.Length],a=Pixels,b=n.Pixels;
            var opt=new ParallelOptions{ CancellationToken=cancel, MaxDegreeOfParallelism=Math.Min(12,Environment.ProcessorCount) };
            if(amount<=100) {
                byte[] table=new byte[65536];
                for(int first=0;first<256;first++) for(int second=0;second<256;second++){
                    table[first*256+second]=amount==100?(byte)second:Encode(lin[first]*(1-k)+lin[second]*k);
                }
                Parallel.For(0,H,opt,delegate(int y){
                    int end=(y+1)*W*4;
                    for(int i=y*W*4;i<end;i+=4){
                        dst[i]=table[256*a[i]+b[i]]; dst[i+1]=table[256*a[i+1]+b[i+1]];
                        dst[i+2]=table[256*a[i+2]+b[i+2]]; dst[i+3]=a[i+3];
                    }
                });
            } else {
                Parallel.For(0,H,opt,delegate(int y){
                    int end=(y+1)*W*4;
                    const double f=1.0/512;
                    for(int i=y*W*4;i<end;i+=4){
                        double r=lin[b[i+2]],g=lin[b[i+1]],bl=lin[b[i]];
                        double ya=f+.2126*lin[a[i+2]]+.7152*lin[a[i+1]]+.0722*lin[a[i]];
                        double yn=f+.2126*r+.7152*g+.0722*bl;
                        double q=Math.Max(.5,Math.Min(2,yn/ya));
                        double factor=amount==200?q:Math.Pow(q,k-1);
                        factor/=Math.Max(1,factor*Math.Max(r,Math.Max(g,bl)));
                        dst[i]=Lookup(bl*factor); dst[i+1]=Lookup(g*factor); dst[i+2]=Lookup(r*factor); dst[i+3]=a[i+3];
                    }
                });
            }
            return new Photo(W,H,dst,DpiX,DpiY);
        }
    }
}
