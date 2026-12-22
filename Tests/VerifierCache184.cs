using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Threading;
using System.Web.Script.Serialization;

static class VerifierCache184
{
    sealed class Options {
        public int Width=23,Height=21,Step=1,Reference=2;
        public bool Zigzag=true,Average=true,Background=true,Elements=true,Keep=true,Disk=true;
        public double Floor=1000,AxisOffset;
        public CancellationToken Token;
        public Action<int> Progress;
    }
    sealed class Result { public string Fingerprint;public long Bytes,Written;public int Disk,Ram;public string Notice; }
    sealed class Reader {
        readonly Assembly app;
        public Reader(string path){app=Assembly.LoadFile(Path.GetFullPath(path));}
        Type T(string name){return app.GetType(name,true);}
        object New(string name){return Activator.CreateInstance(T(name),true);}
        static void Set(object o,string name,object value){var f=o.GetType().GetField(name);if(f!=null)f.SetValue(o,value);}
        static object Get(object o,string name,object fallback){var f=o.GetType().GetField(name);return f==null?fallback:f.GetValue(o);}
        public Result Build(string data,string cache,Options options,object existing=null) {
            object engine=existing??New("QuickEngine");
            var inputs=new object[2];
            for(int i=0;i<2;i++){
                string path=Path.Combine(data,"voie"+i,"spectro.dat");
                object cal=T("WavelengthCalibration").GetMethod("Load").Invoke(null,new object[]{path});
                var axis=((double[])cal.GetType().GetProperty("longueurs_onde").GetValue(cal,null)).Select(x=>x+options.AxisOffset).ToArray();
                inputs[i]=New("CalibratedInput");Set(inputs[i],"Path",path);Set(inputs[i],"Name","voie"+i);Set(inputs[i],"Wavelengths",axis);
            }
            Array selected=Array.CreateInstance(T("Evidence+Finding"),3);
            int[] pixels={200,800,300};int[] devices={0,1,0};
            for(int i=0;i<3;i++){var f=New("Evidence+Finding");Set(f,"Pixel",pixels[i]);Set(f,"Input",inputs[devices[i]]);selected.SetValue(f,i);}
            Set(engine,"Elements",options.Elements?new[]{"Ni","Mn","Fe"}:null);Set(engine,"Average",options.Average);Set(engine,"Step",options.Step);
            Set(engine,"Background",options.Background);Set(engine,"Reference",options.Reference);Set(engine,"Floor",options.Floor);Set(engine,"Keep",options.Keep);
            Set(engine,"DiskEnabled",options.Disk);Set(engine,"CacheDirectory",cache);Set(engine,"Multi",true);Set(engine,"Token",options.Token);Set(engine,"Progress",options.Progress);
            var high=new double[3];Bitmap[] maps;
            try{maps=(Bitmap[])T("QuickEngine").GetMethod("Build").Invoke(engine,new object[]{selected,high,options.Width,options.Height,options.Zigzag,Enum.Parse(T("SpectrumFormat"),"U16")});}
            catch(TargetInvocationException ex){throw ex.InnerException;}
            try {
                var values=(float[][])Get(engine,"Numeric",null);var low=(double[])Get(engine,"Low",null);var signatures=new List<string>();
                for(int i=0;i<3;i++){
                    var bytes=new byte[values[i].Length*4];Buffer.BlockCopy(values[i],0,bytes,0,bytes.Length);
                    signatures.Add(Hash(bytes));signatures.Add(Pixels(maps[i]));
                    signatures.Add(BitConverter.DoubleToInt64Bits(low[i])+":"+BitConverter.DoubleToInt64Bits(high[i]));
                }
                return new Result{Fingerprint=string.Join("|",signatures),Bytes=(long)Get(engine,"BytesRead",0L),Written=(long)Get(engine,"CacheBytesWritten",0L),
                    Disk=(int)Get(engine,"DiskHits",0),Ram=(int)Get(engine,"Hits",0),Notice=(string)Get(engine,"CacheMessage",null)};
            }finally{foreach(var bmp in maps)bmp.Dispose();}
        }
        public object Engine(){return New("QuickEngine");}
        public void Clear(object engine){T("QuickEngine").GetMethod("Clear").Invoke(engine,null);}
        public long ClearDisk(object engine){return (long)T("QuickEngine").GetMethod("ClearDisk").Invoke(engine,null);}
    }
    static int checks;
    static readonly List<object> results=new List<object>();
    static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");}
    static string Pixels(Bitmap bmp){
        var data=bmp.LockBits(new Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try{var bytes=new byte[bmp.Width*bmp.Height*4];for(int y=0;y<bmp.Height;y++)Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),bytes,y*bmp.Width*4,bmp.Width*4);return Hash(bytes);}
        finally{bmp.UnlockBits(data);}
    }
    static void Check(bool success,string message){if(!success)throw new Exception(message);checks++;}
    static void Fixture(string root){
        for(int channel=0;channel<2;channel++){
            string dir=Path.Combine(root,"voie"+channel);Directory.CreateDirectory(dir);
            var axis=Enumerable.Range(0,2048).Select(i=>300+channel*300+i*.1).ToArray();
            File.WriteAllText(Path.Combine(dir,"longueurs-onde-nm.json"),new JavaScriptSerializer().Serialize(new{unite="nm",nx=23,ny=21,miroir_x=false,longueurs_onde=axis,note=1}));
            using(var file=new BinaryWriter(File.Create(Path.Combine(dir,"spectro.dat")))){
                for(int n=0;n<23*21-7;n++){
                    var y=Enumerable.Repeat((ushort)100,2048).ToArray();
                    y[200]=(ushort)(n%13==0?50:1000+3*n);y[300]=(ushort)(n/23<10?500:2100);
                    y[800]=(ushort)(n%31==0?65535:7000+n);
                    foreach(ushort value in y)file.Write(value);file.Write((uint)(n*20));
                }
            }
        }
    }
    static Result Compare(Reader before,Reader after,string data,string cache,Options options,string name,object engine=null){
        var a=before.Build(data,Path.Combine(data,"temoin"),options);var b=after.Build(data,cache,options,engine);
        Check(a.Fingerprint==b.Fingerprint,"Différence scientifique : "+name);
        results.Add(new{name=name,identical=true,datBytes=b.Bytes,diskHits=b.Disk,ramHits=b.Ram,cacheWritten=b.Written,notice=b.Notice});
        Console.WriteLine("PASS "+name+"; DAT="+b.Bytes+"; disque="+b.Disk+"; RAM="+b.Ram);
        return b;
    }
    public static void Main(string[] args){try{Run(args);}catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}}
    static void Run(string[] args){
        var before=new Reader(args[0]);var after=new Reader(args[1]);
        string root=Path.GetFullPath(args[2]),data=Path.Combine(root,"donnees"),cache=Path.Combine(root,"cache");
        Directory.CreateDirectory(root);Fixture(data);
        var options=new Options();var r=Compare(before,after,data,cache,options,"creation");
        Check(r.Bytes>0 && r.Written>0 && r.Disk==0,"Cache initial non créé");
        r=Compare(before,after,data,cache,options,"nouvelle-instance");Check(r.Bytes==0&&r.Disk==3,"Cache permanent non reutilise");
        var engine=after.Engine();Compare(before,after,data,cache,options,"chargement-RAM",engine);
        r=Compare(before,after,data,cache,options,"reutilisation-RAM",engine);Check(r.Bytes==0&&r.Ram==3,"Cache RAM non reutilise");
        after.Clear(engine);r=Compare(before,after,data,cache,options,"RAM-liberee-disque-conserve",engine);Check(r.Bytes==0&&r.Disk==3,"Liberer RAM supprime le disque");
        options.Background=false;r=Compare(before,after,data,cache,options,"signal-brut");Check(r.Bytes==0&&r.Disk==3,"Relit DAT pour signal brut");
        options.Background=true;options.Floor=1800;r=Compare(before,after,data,cache,options,"seuil-reference");Check(r.Bytes==0,"Relit DAT pour changement de seuil");
        options.Floor=1000;options.Reference=-1;r=Compare(before,after,data,cache,options,"sans-division");Check(r.Bytes==0,"Relit DAT pour retrait reference");
        options.Reference=2;options.Average=false;r=Compare(before,after,data,cache,options,"pleine-resolution");Check(r.Bytes==0,"Relit DAT pour moyenne desactivee");
        options.Elements=false;r=Compare(before,after,data,cache,options,"palette-orange");Check(r.Bytes==0,"Relit DAT pour palette");
        options.Elements=true;options.Average=true;options.Zigzag=false;r=Compare(before,after,data,cache,options,"invalidation-zigzag");Check(r.Bytes>0&&r.Disk==0,"Zigzag non invalide");
        options.Zigzag=true;options.Width=21;options.Height=23;r=Compare(before,after,data,cache,options,"invalidation-grille");Check(r.Bytes>0&&r.Disk==0,"Grille non invalidee");
        options.Width=23;options.Height=21;options.Step=2;r=Compare(before,after,data,cache,options,"apercu");Check(r.Bytes>0&&r.Disk==0,"Apercu reutilise une autre grille");
        r=Compare(before,after,data,cache,options,"apercu-reouvert");Check(r.Bytes==0&&r.Disk==3,"Apercu non conserve");options.Step=1;
        string cal=Path.Combine(data,"voie0","longueurs-onde-nm.json");string text=File.ReadAllText(cal);DateTime stamp=File.GetLastWriteTimeUtc(cal);
        File.WriteAllText(cal,text.Replace("\"note\":1","\"note\":2"));File.SetLastWriteTimeUtc(cal,stamp);
        r=Compare(before,after,data,cache,options,"invalidation-contenu-calibration");Check(r.Bytes>0&&r.Disk==1,"Contenu calibration non pris en compte");
        text=File.ReadAllText(cal);File.WriteAllText(cal,text.Replace("\"miroir_x\":false","\"miroir_x\":true"));
        r=Compare(before,after,data,cache,options,"invalidation-miroir");Check(r.Bytes>0&&r.Disk==1,"Miroir non pris en compte");
        options.AxisOffset=.001;r=Compare(before,after,data,cache,options,"invalidation-grille-memoire");Check(r.Bytes>0&&r.Disk==0,"Grille spectrale ignoree");options.AxisOffset=0;
        string dat=Path.Combine(data,"voie0","spectro.dat");using(var f=new FileStream(dat,FileMode.Open,FileAccess.Write)){f.Position=200*2;f.WriteByte(123);}
        File.SetLastWriteTimeUtc(dat,File.GetLastWriteTimeUtc(dat).AddSeconds(1));
        r=Compare(before,after,data,cache,options,"invalidation-DAT-modifie");Check(r.Bytes>0&&r.Disk==1,"DAT modifie reutilise");
        using(var file=new FileStream(dat,FileMode.Append))file.Write(new byte[4100],0,4100);
        r=Compare(before,after,data,cache,options,"invalidation-taille-DAT");Check(r.Bytes>0&&r.Disk==1,"Taille DAT ignoree");
        // Use a clean cache so every damaged entry belongs to the active selection.
        cache=Path.Combine(root,"corruption");Compare(before,after,data,cache,options,"cache-a-corrompre");
        string entry=Directory.GetFiles(cache,"*.lsc")[0];using(var f=new FileStream(entry,FileMode.Open,FileAccess.ReadWrite)){f.Position=f.Length-35;int b=f.ReadByte();f.Position--;f.WriteByte((byte)(b^1));}
        r=Compare(before,after,data,cache,options,"empreinte-invalide");Check(r.Bytes>0&&r.Disk==2&&r.Notice!=null,"Cache corrompu accepte");
        entry=Directory.GetFiles(cache,"*.lsc")[0];using(var f=new FileStream(entry,FileMode.Open,FileAccess.Write))f.SetLength(40);
        r=Compare(before,after,data,cache,options,"cache-tronque");Check(r.Bytes>0&&r.Disk==2,"Cache tronque accepte");
        entry=Directory.GetFiles(cache,"*.lsc")[0];using(var f=new FileStream(entry,FileMode.Open,FileAccess.Write)){f.Position=8;f.WriteByte(99);}
        r=Compare(before,after,data,cache,options,"version-cache-inconnue");Check(r.Bytes>0&&r.Disk==2,"Ancien format accepte");
        string blocked=Path.Combine(root,"dossier-indisponible");File.WriteAllText(blocked,"fichier, pas un dossier");
        r=Compare(before,after,data,blocked,options,"ecriture-indisponible");Check(r.Bytes>0&&r.Notice!=null,"Erreur cache silencieuse");
        options.Disk=false;r=Compare(before,after,data,cache,options,"cache-disque-desactive");Check(r.Bytes>0&&r.Disk==0&&r.Written==0,"Desactivation ignoree");options.Disk=true;
        options.Keep=false;r=Compare(before,after,data,cache,options,"sans-RAM");Check(r.Bytes==0&&r.Disk==3,"Cache disque depend de RAM");
        var cancel=new CancellationTokenSource();cancel.Cancel();options.Token=cancel.Token;bool cancelled=false;
        try{after.Build(data,cache,options);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"Annulation ignoree");options.Token=CancellationToken.None;
        options.Zigzag=false;options.Progress=v=>cancel.Cancel();options.Token=cancel.Token;cancel.Dispose();cancel=new CancellationTokenSource();options.Token=cancel.Token;
        string partial=Path.Combine(root,"interrompu");cancelled=false;
        try{after.Build(data,partial,options);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled && (!Directory.Exists(partial)||Directory.GetFiles(partial).Length==0),"Cache partiel publie apres annulation");
        options.Token=CancellationToken.None;options.Progress=null;options.Zigzag=true;
        engine=after.Engine();Compare(before,after,data,cache,options,"avant-purge",engine);
        File.WriteAllText(Path.Combine(cache,"ne-pas-supprimer.txt"),"conserver");
        Check(after.ClearDisk(engine)>0&&Directory.GetFiles(cache,"*.lsc").Length==0&&File.Exists(Path.Combine(cache,"ne-pas-supprimer.txt")),"Purge hors perimetre");
        r=Compare(before,after,data,cache,options,"apres-purge",engine);Check(r.Bytes>0&&r.Disk==0,"Purge sans effet");
        File.WriteAllText(Path.Combine(root,"verification.json"),new JavaScriptSerializer().Serialize(new{checks=checks,cases=results}));
        Console.WriteLine("PASS "+checks+" controles; donnees numeriques, masques, echelles et pixels identiques au temoin");
    }
}
