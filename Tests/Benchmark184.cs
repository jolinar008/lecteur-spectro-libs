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
        if(args.Contains("--nist")){
            var paths=axes.Keys.OrderBy(k=>axes[k][0]).ToArray();
            Array ins=Array.CreateInstance(T("CalibratedInput"),paths.Length);
            for(int i=0;i<paths.Length;i++)ins.SetValue(inputs[paths[i]],i);
            var zones=new List<object>();
            for(int z=0;z<12;z++){
                var grid=new List<double>();var values=new List<double>();var seg=new List<int>();var sat=new List<bool>();
                for(int i=0;i<paths.Length;i++){
                    var bytes=new byte[4100*100];
                    using(var file=File.OpenRead(paths[i])){
                        file.Position=(long)(150+z*320)*width*4100+450*4100;
                        for(int offset=0;offset<bytes.Length;){
                            int n=file.Read(bytes,offset,bytes.Length-offset);
                            if(n==0)throw new EndOfStreamException();offset+=n;
                        }
                    }
                    var axis=axes[paths[i]];
                    for(int j=0;j<axis.Length;j++){
                        if(grid.Count>0 && axis[j]<=grid.Last())continue;
                        double sum=0;bool clipped=false;
                        for(int k=0;k<100;k++){
                            int v=BitConverter.ToUInt16(bytes,4100*k+2*j);
                            sum+=v;clipped|=v==65535;
                        }
                        grid.Add(axis[j]);values.Add(sum/100);seg.Add(i);sat.Add(clipped);
                    }
                }
                var spec=New("JointSpectrum");Set(spec,"Axis",grid.ToArray());Set(spec,"Values",values.ToArray());Set(spec,"Segments",seg.ToArray());
                var zone=New("MaterialZone");Set(zone,"Spectrum",spec);Set(zone,"Inputs",ins);Set(zone,"MinimumPeakPercent",20);Set(zone,"Saturation",sat.ToArray());
                zones.Add(zone);
            }
            var database=Path.Combine(Path.GetDirectoryName(app.Location),"NIST-ASD-5.12","raies.txt");
            var timer=Stopwatch.StartNew();
            var evidence=T("Evidence").GetMethod("Get").Invoke(null,new object[]{database,true});
            Console.WriteLine("catalogue_ms="+timer.ElapsedMilliseconds);
            var rank=T("Evidence").GetMethod("Rank");
            timer.Restart();
            var reportLines=new List<string>();
            foreach(var zone in zones){
                Set(zone,"Evidence",evidence);
                string label=(string)rank.Invoke(evidence,new object[]{zone});
                reportLines.Add(label);
            }
            timer.Stop();
            Console.WriteLine("12_profils_ms="+timer.Elapsed.TotalMilliseconds);
            File.WriteAllLines(Path.Combine(output,"nist.txt"),reportLines);
            return;
        }
        var names=new[]{"Ni","Ni","Mn","Mn","Fe","Fe","H"};
        var nm=new[]{339.2986,341.4764,403.0755,403.3070,385.9910,487.1320,656.2800};
        bool uv=args.Contains("--fe248");
        if(uv || args.Contains("--both")){
            names=names.Concat(new[]{"Fe"}).ToArray();
            nm=nm.Concat(new[]{248.327}).ToArray();
        }
        int reference=uv?7:4;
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
        Set(engine,"Keep",true);Set(engine,"Multi",true);Set(engine,"Step",step);Set(engine,"Reference",absolute?-1:reference);int arg=Array.IndexOf(args,"--floor");
        double cutoff=arg<0?1000:int.Parse(args[arg+1]);
        if(cutoff<1||cutoff>65535)throw new ArgumentException("Seuil hors plage");
        Set(engine,"Floor",cutoff);
        var disk=T("QuickEngine").GetField("DiskEnabled");if(disk!=null)disk.SetValue(engine,!args.Contains("--no-disk"));
        var dirField=T("QuickEngine").GetField("CacheDirectory");if(dirField!=null)dirField.SetValue(engine,Path.GetFullPath(args[3]));
        if(args.Contains("--otsu") || args.Contains("--reject"))
            Set(engine,"ConfirmFloor",new Func<int,int,int,int,int,bool>((k,a,b,n,pos)=>{
                Console.WriteLine("Otsu="+k+" actuel="+a+" proposé="+b+" total="+n+" valides="+pos);
                return args.Contains("--otsu");
            }));
        if(args.Contains("--triptychs")){
            if(nm.Length<8)throw new ArgumentException("Utiliser --both");
            var method=T("QuickDialog").GetMethod("CompareChannels",BindingFlags.Static|BindingFlags.NonPublic);
            var images=(Bitmap[])method.Invoke(null,new object[]{engine,selected,names,width,height,true,new[]{4,7},new[]{385,100},10,null});
            int index=0;
            foreach(int i in new[]{0,1,2,3,5,6})using(var image=images[index++])
                image.Save(Path.Combine(output,names[i]+"-"+nm[i].ToString("F4",System.Globalization.CultureInfo.InvariantCulture)+".png"),ImageFormat.Png);
            return;
        }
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
            Set(snap,"Background",!raw);Set(snap,"Floor",Get(engine,"Floor"));Set(snap,"Reference",absolute?-1:reference);Set(snap,"Mode",absolute?"H11 · sans normalisation":args.Contains("--otsu") && (bool)Optional(engine,"AppliedFloor")?"H11 · seuil Otsu":"H11 · seuil manuel");
            Set(snap,"Maps",maps);Set(snap,"Values",values);Set(snap,"Names",names);Set(snap,"Devices",devices);Set(snap,"Colors",names);
            Set(snap,"Lines",nm);Set(snap,"Channels",channels);Set(snap,"Min",Get(engine,"Low"));Set(snap,"Max",scales);
            var ids=Enumerable.Range(0,nm.Length).Where(i=>absolute||i!=reference).ToArray();
            var copy=T("MapReport").GetMethod("Freeze").Invoke(snap,new object[]{ids,true});var exports=Stopwatch.StartNew();
            T("MapReport").GetMethod("Write").Invoke(copy,new object[]{Path.Combine(output,"Rapport"),"Acquisition de test","Comparaison des références Fe","Sélection de vérification : aucune attribution chimique déduite de ce test.",ids,true,true,true});
            exports.Stop();foreach(var bmp in (Bitmap[])Get(copy,"Maps"))if(bmp!=null)bmp.Dispose();
            var report=new{exe=Path.GetFullPath(args[0]),exeSHA256=FileHash(args[0]),source=root,nx=width,ny=height,zigzag=true,step=step,average=average,background=!raw,reference=absolute?-1:reference,floor=Get(engine,"Floor"),
                seconds=watch.Elapsed.TotalSeconds,exportSeconds=exports.Elapsed.TotalSeconds,datBytesRead=Get(engine,"BytesRead"),ramHits=Get(engine,"Hits"),
                diskHits=Optional(engine,"DiskHits"),cacheBytesRead=Optional(engine,"CacheBytesRead"),cacheBytesWritten=Optional(engine,"CacheBytesWritten"),cacheMessage=Optional(engine,"CacheMessage"),
                peakWorkingSet=Process.GetCurrentProcess().PeakWorkingSet64,maps=records,csvSHA256=FileHash(Path.Combine(output,"Rapport","Cartographie.csv"))};
            string json=new JavaScriptSerializer{MaxJsonLength=int.MaxValue}.Serialize(report);File.WriteAllText(Path.Combine(output,"resultats.json"),json);
            Console.WriteLine(json);
        }finally{foreach(var bmp in maps)bmp.Dispose();}
    }
}
