using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

static class Benchmark184
{
    static Assembly app;
    static Type T(string name){return app.GetType(name,true);}
    static object New(string name){return Activator.CreateInstance(T(name),true);}
    static void Set(object target,string name,object value){target.GetType().GetField(name).SetValue(target,value);}
    static object Get(object target,string name){return target.GetType().GetField(name).GetValue(target);}
    static object Optional(object target,string name){var f=target.GetType().GetField(name);return f==null?null:f.GetValue(target);}
    static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");}
    static string FileHash(string file){using(var sha=SHA256.Create())using(var stream=File.OpenRead(file))return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");}
    static string BitmapHash(Bitmap bmp){
        var data=bmp.LockBits(new Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try{var bytes=new byte[bmp.Width*bmp.Height*4];for(int y=0;y<bmp.Height;y++)Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),bytes,y*bmp.Width*4,bmp.Width*4);return Hash(bytes);}
        finally{bmp.UnlockBits(data);}
    }
    public static void Main(string[] args)
    {
        try{Run(args);}catch(Exception ex){Console.Error.WriteLine(ex is TargetInvocationException?ex.InnerException:ex);Environment.ExitCode=1;}
    }
    static void Run(string[] args)
    {
        app=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        string root=Path.GetFullPath(args[1]),output=Path.GetFullPath(args[2]);Directory.CreateDirectory(output);
        var axes=new Dictionary<string,double[]>();var inputs=new Dictionary<string,object>();
        int width=0,height=0;
        foreach(string dir in Directory.GetDirectories(root).OrderBy(x=>x)){
            string path=Path.Combine(dir,"spectro.dat");if(!File.Exists(path))continue;
            object cal=T("WavelengthCalibration").GetMethod("Load").Invoke(null,new object[]{path});
            var x=(double[])cal.GetType().GetProperty("longueurs_onde").GetValue(cal,null);
            int w=(int)cal.GetType().GetProperty("nx").GetValue(cal,null),h=(int)cal.GetType().GetProperty("ny").GetValue(cal,null);
            if(width==0){width=w;height=h;}else if(width!=w||height!=h)throw new Exception("Grilles incompatibles");
            var input=New("CalibratedInput");Set(input,"Path",path);Set(input,"Name",Path.GetFileName(dir));Set(input,"Wavelengths",x);
            axes.Add(path,x);inputs.Add(path,input);
        }
        var names=new[]{"Ni","Ni","Mn","Mn","Fe","Fe","H"};
        var nm=new[]{339.2986,341.4764,403.0755,403.3070,385.9910,487.1320,656.2800};
        Array selected=Array.CreateInstance(T("Evidence+Finding"),nm.Length);
        var channels=new double[nm.Length];var devices=new string[nm.Length];var pixels=new int[nm.Length];
        for(int i=0;i<nm.Length;i++){
            string path=null;int p=-1;double distance=double.MaxValue;
            foreach(var pair in axes)for(int j=8;j<2041;j++){
                double delta=Math.Abs(pair.Value[j]-nm[i]);if(delta<distance){distance=delta;path=pair.Key;p=j;}
            }
            if(distance>.2)throw new Exception("Raie hors bande : "+nm[i]);
            var line=New("Evidence+Line");Set(line,"Element",names[i]);Set(line,"Nm",nm[i]);
            var finding=New("Evidence+Finding");Set(finding,"Line",line);Set(finding,"Input",inputs[path]);Set(finding,"Pixel",p);
            selected.SetValue(finding,i);channels[i]=axes[path][p];devices[i]=(string)Get(inputs[path],"Name");pixels[i]=p;
        }
        var engine=New("QuickEngine");
        bool raw=args.Contains("--raw"),absolute=args.Contains("--absolute"),average=!args.Contains("--no-average"),elements=!args.Contains("--orange");
        int step=args.Contains("--preview")?20:1;
        Set(engine,"Elements",elements?names:null);Set(engine,"Average",average);Set(engine,"Background",!raw);
        Set(engine,"Keep",true);Set(engine,"Multi",true);Set(engine,"Step",step);Set(engine,"Reference",absolute?-1:4);Set(engine,"Floor",1000.0);
        var disk=T("QuickEngine").GetField("DiskEnabled");if(disk!=null)disk.SetValue(engine,!args.Contains("--no-disk"));
        var dirField=T("QuickEngine").GetField("CacheDirectory");if(dirField!=null)dirField.SetValue(engine,Path.GetFullPath(args[3]));
        int previous=-1;
        Set(engine,"Progress",new Action<int>(v=>{int k=v/10;if(k>previous){previous=k;Console.WriteLine("progress="+v);}}));
        var scales=new double[nm.Length];var watch=Stopwatch.StartNew();
        var maps=(Bitmap[])T("QuickEngine").GetMethod("Build").Invoke(engine,new object[]{selected,scales,width,height,true,Enum.Parse(T("SpectrumFormat"),"U16")});
        watch.Stop();
        try{
            var values=(float[][])Get(engine,"Numeric");var records=new List<object>();
            for(int i=0;i<maps.Length;i++){
                var bytes=new byte[values[i].Length*4];Buffer.BlockCopy(values[i],0,bytes,0,bytes.Length);
                File.WriteAllBytes(Path.Combine(output,"valeurs-"+i+".bin"),bytes);
                maps[i].Save(Path.Combine(output,"carte-"+i+".png"),ImageFormat.Png);
                records.Add(new{element=names[i],nm=nm[i],device=devices[i],pixel=pixels[i],channelNm=channels[i],width=maps[i].Width,height=maps[i].Height,
                    numericSHA256=Hash(bytes),pixelsSHA256=BitmapHash(maps[i]),missing=values[i].Count(float.IsNaN),zeros=values[i].Count(v=>v==0),low=((double[])Get(engine,"Low"))[i],high=scales[i]});
            }
            var snap=New("MapReport");Set(snap,"Width",width);Set(snap,"Height",height);Set(snap,"Reverse",true);Set(snap,"Step",average&&step==1?10:step);
            Set(snap,"Background",!raw);Set(snap,"Floor",1000.0);Set(snap,"Reference",absolute?-1:4);Set(snap,"Mode","Comparaison H11 · paramètres identiques");
            Set(snap,"Maps",maps);Set(snap,"Values",values);Set(snap,"Names",names);Set(snap,"Devices",devices);Set(snap,"Colors",names);
            Set(snap,"Lines",nm);Set(snap,"Channels",channels);Set(snap,"Min",Get(engine,"Low"));Set(snap,"Max",scales);
            var ids=Enumerable.Range(0,nm.Length).Where(i=>absolute||i!=4).ToArray();
            var copy=T("MapReport").GetMethod("Freeze").Invoke(snap,new object[]{ids,true});var exports=Stopwatch.StartNew();
            T("MapReport").GetMethod("Write").Invoke(copy,new object[]{Path.Combine(output,"Rapport"),"H11-BL2-M2-Bas-5","Comparaison des versions","Sélection de vérification : aucune attribution chimique déduite de ce test.",ids,true,true,true});
            exports.Stop();foreach(var bmp in (Bitmap[])Get(copy,"Maps"))if(bmp!=null)bmp.Dispose();
            var report=new{exe=Path.GetFullPath(args[0]),exeSHA256=FileHash(args[0]),source=root,nx=width,ny=height,zigzag=true,step=step,average=average,background=!raw,reference=absolute?-1:4,floor=1000,
                seconds=watch.Elapsed.TotalSeconds,exportSeconds=exports.Elapsed.TotalSeconds,datBytesRead=Get(engine,"BytesRead"),ramHits=Get(engine,"Hits"),
                diskHits=Optional(engine,"DiskHits"),cacheBytesRead=Optional(engine,"CacheBytesRead"),cacheBytesWritten=Optional(engine,"CacheBytesWritten"),cacheMessage=Optional(engine,"CacheMessage"),
                peakWorkingSet=Process.GetCurrentProcess().PeakWorkingSet64,maps=records,csvSHA256=FileHash(Path.Combine(output,"Rapport","Cartographie.csv"))};
            string json=new JavaScriptSerializer{MaxJsonLength=int.MaxValue}.Serialize(report);File.WriteAllText(Path.Combine(output,"resultats.json"),json);
            Console.WriteLine(json);
        }finally{foreach(var bmp in maps)bmp.Dispose();}
    }
}
