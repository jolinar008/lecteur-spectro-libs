using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

sealed class QuickEngine
{
    sealed class Slice {
        public ushort[] Center;
        public float[] Net;
        public Slice(int n) { Center = new ushort[n]; Net = new float[n]; for(int i=0;i<n;i++) Net[i]=float.NaN; }
        public Slice(ushort[] center,float[] net) { Center=center;Net=net; }
    }
    readonly Dictionary<string,Slice> cache=new Dictionary<string,Slice>();
    public string[] Elements;
    public float[][] Numeric;
    public double[] Low;
    public bool Average;
    public int BlockSize=10;
    internal bool NumericOnly;
    internal double[][] BlockSums;
    public long BytesRead;
    public int Hits;
    public int DiskHits;
    public long CacheBytesRead,CacheBytesWritten;
    public bool DiskEnabled=true;
    public string CacheDirectory=QuickDiskCache.DefaultDirectory,CacheMessage;
    public bool Background=true, Keep=true, Multi=true;
    public int Reference=-1, Step=1;
    public double Floor=1;
    public Func<int,int,int,int,int,bool> ConfirmFloor;
    public bool AppliedFloor;
    // Otsu sur les moyennes complètes de la référence, classes d’un coup.
    void SuggestFloor(Slice iron,int cols,int rows){
        int block=Elements!=null && Average && Step==1?BlockSize:1;
        int[] hist=new int[65536];
        int valid=0,all=((cols-1)/block+1)*((rows-1)/block+1);
        for(int y=0;y+block<=rows;y+=block){
            Token.ThrowIfCancellationRequested();
            for(int x=0;x+block<=cols;x+=block){
                double sum=0;
                for(int yy=y;yy<y+block;yy++)
                for(int j=yy*cols+x;j<yy*cols+x+block;j++)
                    sum+=float.IsNaN(iron.Net[j])?double.NaN:Background?iron.Net[j]:iron.Center[j];
                if(!double.IsNaN(sum)){hist[(int)(sum/(block*block))]++;valid++;}
            }
        }
        int proposed=Otsu(hist,valid);
        int current=hist.Skip((int)Math.Ceiling(Floor)).Sum();
        int future=proposed==0?0:hist.Skip(proposed).Sum();
        if(ConfirmFloor(proposed,current,future,all,valid) && proposed>0){
            Floor=proposed;AppliedFloor=true;
        }
    }
    internal static int Otsu(int[] hist,int n){
        if(n<100)return 0;
        double total=0,squares=0;
        for(int i=0;i<hist.Length;i++){
            double mass=(double)i*hist[i];
            total+=mass;squares+=i*mass;
        }
        double variance=squares-total*total/n;
        if(variance<=0)return 0;
        int split=0,left=0,last=0;
        double sum=0,best=0,low=0,high=0;
        for(int i=0;i<hist.Length;i++){
            if(hist[i]==0)continue;
            if(last==0 && split>0)last=i;
            sum+=(double)i*hist[i];left+=hist[i];
            if(left==n)break;
            double a=sum/left,b=(total-sum)/(n-left);
            double between=(a-b)*(a-b)*left*(n-left)/n;
            if(between>best){
                best=between;low=a;high=b;split=i+1;last=0;
            }
        }
        // Au moins 1 % par classe, séparation nette et contraste suffisant.
        int below=hist.Take(split).Sum();
        if(best<.70*variance || 2*low>=high || Math.Min(below,n-below)<.01*n)return 0;
        return (split+last)/2;
    }
    public CancellationToken Token;
    public Action<int> Progress;
    public void Clear(){cache.Clear();}
    public long ClearDisk(){Clear();return new QuickDiskCache(CacheDirectory).Clear();}
    static string Key(Evidence.Finding f,int w,int h,bool reverse,int step){
        var info=new FileInfo(f.Input.Path);
        string calibration=Path.Combine(info.DirectoryName,"longueurs-onde-nm.json");
        string fileGrid=File.Exists(calibration)?QuickDiskCache.Digest(File.ReadAllBytes(calibration)):"sans-calibration";
        var axis=f.Input.Wavelengths;
        byte[] grid=axis==null?new byte[0]:new byte[checked(axis.Length*8)];
        if(axis!=null)Buffer.BlockCopy(axis,0,grid,0,grid.Length);
        return string.Join("|","U16-center-net7-v1",info.FullName.ToUpperInvariant(),info.Length,info.LastWriteTimeUtc.Ticks,
            info.CreationTimeUtc.Ticks,w,h,reverse,step,f.Pixel,fileGrid,QuickDiskCache.Digest(grid));
    }
    static int U(byte[] buf,int p){return buf[p]|(buf[p+1]<<8);}
    public Bitmap[] Build(Evidence.Finding[] selected,double[] scales,int width,int height,bool zigzag,SpectrumFormat format)
    {
        if(format!=SpectrumFormat.U16 || selected.Length<1 || selected.Length>24 || width<1 || height<1 || Step<1 || BlockSize<1 || BlockSize>100 || Reference>=selected.Length || Floor<=0)
            throw new ArgumentException("Vérifiez les dimensions, le format U16 et les raies (1 à 24).");
        BlockSums=NumericOnly && Average && BlockSize>1?new double[selected.Length][]:null;
        Numeric=new float[selected.Length][];Low=new double[selected.Length];BytesRead=0; Hits=0;
        DiskHits=0;CacheBytesRead=CacheBytesWritten=0;CacheMessage=null;
        var disk=new QuickDiskCache(CacheDirectory);
        Token.ThrowIfCancellationRequested();
        int cols=(width-1)/Step+1,rows=(height-1)/Step+1,count=checked(cols*rows);
        const int size=4100;
        if(!Keep)Clear();
        bool[] reverse=selected.Select(f=>WavelengthCalibration.ReverseColumns(f.Input.Path)).ToArray();
        string[] keys=selected.Select((f,i)=>Key(f,width,height,zigzag,Step)+"|"+reverse[i]).ToArray();
        foreach(string key in cache.Keys.Except(keys).ToArray())cache.Remove(key);
        var parts=new Slice[selected.Length];
        var todo=new List<int>();
        var missing=new List<int>();
        for(int i=0;i<parts.Length;i++){
            int p=selected[i].Pixel;
            if(p<8||p>=2041) throw new ArgumentException("Raie trop proche du bord de la voie.");
            if(cache.TryGetValue(keys[i],out parts[i]))Hits++;
            else missing.Add(i);
        }
        // Un lecteur indépendant par canal, comptabilité réunie après lecture.
        var readers=new QuickDiskCache[parts.Length];
        if(DiskEnabled)Parallel.ForEach(missing,new ParallelOptions{
            CancellationToken=Token,MaxDegreeOfParallelism=Multi?Math.Min(4,Environment.ProcessorCount):1
        },i=>{
            var reader=readers[i]=new QuickDiskCache(CacheDirectory);
            ushort[] center;float[] net;
            if(reader.TryLoad(keys[i],count,Token,out center,out net))
                parts[i]=new Slice(center,net);
        });
        foreach(int i in missing){
            if(readers[i]!=null){
                disk.BytesRead+=readers[i].BytesRead;
                if(readers[i].Message!=null)disk.Message=readers[i].Message;
            }
            if(parts[i]!=null){
                DiskHits++;
                if(Keep)cache[keys[i]]=parts[i];
            }else{parts[i]=new Slice(count);todo.Add(i);}
        }
        var groups=todo.GroupBy(i=>selected[i].Input.Path).ToArray();
        int done=0;
        var options=new ParallelOptions { CancellationToken=Token, MaxDegreeOfParallelism=Multi?Math.Min(8,Environment.ProcessorCount):1 };
        foreach(var group in groups){
            var indices=group.ToArray();
            int[] offsets=indices.Select(i=>selected[i].Pixel*2).ToArray();
            var slices=indices.Select(i=>parts[i]).ToArray();
            bool mirror=reverse[indices[0]];
            int chunk=Step==1?1024:Math.Min(4096,width);
            var buffer=new byte[size*chunk];
            using(var file=new FileStream(group.Key,FileMode.Open,FileAccess.Read,FileShare.Read,4096,
                Step==1?FileOptions.SequentialScan:FileOptions.RandomAccess)){
                if(file.Length%size!=0)throw new IOException("Taille U16 incohérente : "+group.Key);
                long total=Math.Min(file.Length/size,(long)width*height);
                for(long first=0;first<total;){
                    Token.ThrowIfCancellationRequested();
                    int take=(int)Math.Min(chunk,total-first);
                    if(Step!=1)take=Math.Min(take,width-(int)(first%width));
                    if(file.Position!=first*size)file.Position=first*size;
                    int bytes=take*size,at=0;
                    while(at<bytes){int got=file.Read(buffer,at,bytes-at);if(got==0)throw new EndOfStreamException();at+=got;}
                    BytesRead+=bytes;
                    long origin=first;
                    Parallel.For(0,(take+255)/256,options,block=>{
                        int end=Math.Min(take,(block+1)*256);
                        for(int r=block*256;r<end;r++){
                            long n=origin+r;
                            int y=(int)(n/width),x=(int)(n%width);
                            if(mirror^(zigzag&&(y&1)!=0)) x=width-1-x;
                            if(x%Step!=0)continue;
                            int pos=(y/Step)*cols+x/Step;
                            for(int j=0;j<slices.Length;j++){
                                int k=r*size+offsets[j], raw=U(buffer,k);
                                slices[j].Center[pos]=(ushort)raw;
                                slices[j].Net[pos]=Math.Max(0,raw-.5f*(U(buffer,k-14)+U(buffer,k+14)));
                            }
                        }
                    });
                    first+=take;
                    if(Step>1 && first%width==0)first+=(long)(Step-1)*width;
                    if(Progress!=null)Progress((int)(90*(done+Math.Min(1,first/(double)total))/groups.Length));
                }
            }
            foreach(int i in indices){
                if(keys[i]!=Key(selected[i],width,height,zigzag,Step)+"|"+reverse[i])throw new IOException("Fichier modifié pendant la lecture.");
                if(Keep)cache[keys[i]]=parts[i];
                if(DiskEnabled)disk.Save(keys[i],parts[i].Center,parts[i].Net,Token);
            }
            done++;
        }
        for(int i=0;i<selected.Length;i++)
            if(keys[i]!=Key(selected[i],width,height,zigzag,Step)+"|"+reverse[i])throw new IOException("Fichier ou calibration modifié pendant le calcul.");
        if(DiskEnabled)disk.Trim(keys);
        CacheBytesRead=disk.BytesRead;CacheBytesWritten=disk.BytesWritten;CacheMessage=disk.Message;
        AppliedFloor=false;
        if(Reference>=0 && ConfirmFloor!=null)SuggestFloor(parts[Reference],cols,rows);
        var result=new Bitmap[parts.Length];
        try{
            Parallel.For(0,parts.Length,new ParallelOptions{MaxDegreeOfParallelism=Multi?3:1,CancellationToken=Token},i=>{
                bool ratio=Reference>=0 && Reference!=i;
                if(Elements!=null){
                    int block=Average && Step==1?BlockSize:1;
                    int w=(cols-1)/block+1,h=(rows-1)/block+1;
                    var signal=parts[i];var iron=ratio?parts[Reference]:null;
                    var z=new float[w*h];
                    var totals=BlockSums==null?null:(BlockSums[i]=new double[w*h]);
                    for(int y=0;y<h;y++){
                        Token.ThrowIfCancellationRequested();
                        for(int x=0;x<w;x++){
                            double sum=0,den=0;int n=0;
                            for(int yy=y*block;yy<Math.Min(rows,(y+1)*block);yy++)
                            for(int xx=x*block;xx<Math.Min(cols,(x+1)*block);xx++){
                                int j=yy*cols+xx;
                                if(float.IsNaN(signal.Net[j]) || (ratio&&float.IsNaN(iron.Net[j])))continue;
                                sum+=Background?signal.Net[j]:signal.Center[j];
                                if(ratio)den+=Background?iron.Net[j]:iron.Center[j];
                                n++;
                            }
                            if(totals!=null)totals[y*w+x]=n==block*block?sum:double.NaN;
                            z[y*w+x]=n!=block*block||(ratio&&den<n*Floor)?float.NaN:(float)(sum/(ratio?den:n));
                        }
                    }
                    Numeric[i]=z;
                    if(!NumericOnly)result[i]=ElementColors.Draw(z,w,h,Elements[i],Low,scales,i);
                    return;
                }
                var values=Background&&!ratio?parts[i].Net:new float[count];
                int[] hist=ratio?null:new int[131071];int valid=0;
                for(int j=0;j<count;j++){
                    if((j&65535)==0)Token.ThrowIfCancellationRequested();
                    float v=parts[i].Net[j];
                    if(float.IsNaN(v)){if(values!=parts[i].Net)values[j]=float.NaN;continue;}
                    if(!Background)v=parts[i].Center[j];
                    if(ratio){
                        float den=Background?parts[Reference].Net[j]:parts[Reference].Center[j];
                        values[j]=den>=Floor?v/den:float.NaN;
                    }else{
                        if(!Background)values[j]=v;
                        hist[(int)(2*v)]++; valid++;
                    }
                }
                if(ratio){
                    // Échelle en millionièmes pour conserver les rapports inférieurs à un.
                    Numeric[i]=values;
                    values=(float[])values.Clone();
                    for(int j=0;j<count;j++)values[j]*=1000000f;
                    scales[i]=LineMaps.Scale(values);
                }else{
                    int rank=(int)((valid-1)*.99),k=0;
                    while(k<hist.Length-1 && rank>=hist[k])rank-=hist[k++];
                    scales[i]=valid==0?1:Math.Max(1,k*.5);
                }
                if(!ratio)Numeric[i]=values;
                result[i]=LineMaps.Render(values,scales[i],cols,rows);
                if(ratio)scales[i]/=1000000;
            });
            if(Progress!=null)Progress(100);
            return result;
        }catch{foreach(var bmp in result)if(bmp!=null)bmp.Dispose();throw;}
    }
}
sealed partial class SpectroForm
{
    void OpenQuickMaps()
    {
        if(working || sif!=null || (SpectrumFormat)format.SelectedIndex!=SpectrumFormat.U16){
            MessageBox.Show(this,"Choisissez une acquisition DAT U16 + horodatage pour le calcul rapide.");return;
        }
        try {
            var inputs=channels.Length>1?CheckedInputs():new[]{new CalibratedInput{Path=path,Name=Path.GetFileName(path),Wavelengths=wavelengths}};
            inputs=inputs.Where(x=>x.Wavelengths!=null && x.Wavelengths.Length==2048).ToArray();
            if(inputs.Length==0)throw new IOException("Cochez une voie calibrée en nm.");
            int nx=(int)width.Value;
            long total=inputs.Max(x=>new FileInfo(x.Path).Length/4100);
            if(total<1)throw new IOException("Acquisition vide.");
            using(var dlg=new QuickDialog(inputs,nx,checked((int)((total-1)/nx+1)),zigzag.Checked)) dlg.ShowDialog(this);
        } catch(Exception ex){MessageBox.Show(this,ex.Message,"Cartographie rapide");}
    }
}

sealed partial class QuickDialog : Form
{
    sealed class Target {
        public string Name;
        public double Nm;
        public Evidence.Finding Finding;
        public override string ToString(){return Name+"   "+Nm.ToString("F4")+" nm";}
    }
    readonly CalibratedInput[] inputs;
    readonly int nx,ny;
    readonly bool reverse;
    readonly QuickEngine engine=new QuickEngine();
    CancellationTokenSource active;
    readonly FlowLayoutPanel panel=new FlowLayoutPanel { Dock=DockStyle.Left, Width=358, Padding=new Padding(12), AutoScroll=true, WrapContents=false, FlowDirection=FlowDirection.TopDown, BackColor=Color.White };
    readonly CheckedListBox lines=new CheckedListBox{Width=308,Height=122,CheckOnClick=true,IntegralHeight=false};
    readonly Label hint=new Label{Dock=DockStyle.Top,Height=74,Padding=new Padding(10),ForeColor=ReaderTheme.Ink};
    readonly Label state=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(8,0,0,0)};
    readonly ComboBox palette=new ComboBox{Width=308,DropDownStyle=ComboBoxStyle.DropDownList};
    readonly Panel scaleBar=new Panel{Dock=DockStyle.Bottom,Height=36};
    readonly List<string> colors=new List<string>();
    readonly List<string> bounds=new List<string>();
    readonly CheckBox bg=Option("Soustraire le fond local (±7 canaux)",true);
    readonly CheckBox keep=Option("Garder en mémoire dans cette fenêtre",true);
    readonly CheckBox disk=Option("Cache permanent sur disque",true);
    readonly ToolTip cacheTip=new ToolTip();
    readonly CheckBox multi=Option("Calcul multicœur",true);
    readonly ComboBox referenceBox=new ComboBox{Width=308,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Normalisation"};
    Target ReferenceTarget {get{return referenceBox.SelectedItem as Target;}}
    string ReferenceLabel {get{return ReferenceTarget==null?"":ReferenceTarget.ToString();}}
    bool updatingReferences;
    void SyncReferences(){
        var available=lines.CheckedItems.Cast<Target>().ToArray();
        if(referenceBox.Items.Count==available.Length+1 && referenceBox.Items.Cast<object>().Skip(1).SequenceEqual(available.Cast<object>()))return;
        var previous=ReferenceTarget;
        updatingReferences=true;
        try{
            referenceBox.Items.Clear();
            referenceBox.Items.Add("Sans normalisation");
            referenceBox.Items.AddRange(available);
            referenceBox.SelectedIndex=Array.IndexOf(available,previous)+1;
        }finally{updatingReferences=false;}
        if(previous!=ReferenceTarget)floor.Value=1;
    }
    readonly NumericUpDown floor=new NumericUpDown{Minimum=1,Maximum=65535,Value=1,Width=86};
    readonly Panel tabs=new Panel{Dock=DockStyle.Fill,Visible=false,BackColor=Color.White};
    readonly ComboBox choice=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList};
    readonly Label caption=new Label{Dock=DockStyle.Top,Height=54,Padding=new Padding(8,5,8,0)};
    readonly SurfaceView view=new SurfaceView{Dock=DockStyle.Fill};
    readonly List<string> notes=new List<string>();
    readonly Panel left=new Panel{Dock=DockStyle.Left,Width=358,BackColor=Color.White};
    readonly ListView overview=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HeaderStyle=ColumnHeaderStyle.Nonclickable,BorderStyle=BorderStyle.None};
    readonly ProgressBar bar=new ProgressBar{Dock=DockStyle.Bottom,Height=6};
    readonly Button cancel=Btn("Annuler"),save=Btn("Exporter les PNG…");
    readonly List<Bitmap> images=new List<Bitmap>();
    string report;
    static CheckBox Option(string label,bool value){return new CheckBox{Text=label,Checked=value,AutoSize=true};}
    static Button Btn(string label){
        var b=new Button{Text=label,AutoSize=true,Height=36};ReaderTheme.Style(b);return b;
    }
    static FlowLayoutPanel Row(params Control[] controls){
        var row=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty};
        row.Controls.AddRange(controls);return row;
    }
    void Caption(string label){
        panel.Controls.Add(new Label{Text=label,AutoSize=true,ForeColor=ReaderTheme.Accent,Margin=new Padding(3,10,3,5),Font=new Font(Font,FontStyle.Bold)});
    }
    readonly ComboBox symbol=new ComboBox{Width=82,AccessibleName="Élément",MaxLength=2,MaxDropDownItems=15,IntegralHeight=false,DropDownHeight=298};
    readonly ComboBox nm=new ComboBox{Width=134,AccessibleName="Longueur d’onde en nm",DropDownWidth=230,IntegralHeight=false,DropDownHeight=290};
    readonly Label library=new Label{AutoSize=true,MaximumSize=new Size(310,0),ForeColor=ReaderTheme.Muted};
    readonly Button add=Btn("Ajouter");
    Dictionary<string,object[]> catalog;
    internal Task Loading;
    sealed class Item {
        public double Value;
        public string Ion;
        public override string ToString(){return Value.ToString("F4")+"  ·  "+Ion;}
    }
    void ChangeElement(){
        if(catalog==null)return;
        object[] entries;
        nm.BeginUpdate();
        try{
            nm.Items.Clear();nm.Text="";
            if(catalog.TryGetValue(symbol.Text.Trim(),out entries)){
                nm.Items.AddRange(entries);
                nm.SelectedIndex=0;
                library.Text=entries.Length+" raies NIST • intensités élevées en tête";
            }else library.Text="Saisissez une longueur d’onde en nm.";
        }finally{nm.EndUpdate();}
    }
    void FilterLines(){
        object[] entries;
        if(catalog==null||!catalog.TryGetValue(symbol.Text.Trim(),out entries))return;
        string text=nm.Text;
        string prefix=text.Trim().Replace(',','.');
        int caret=nm.SelectionStart;
        var matches=entries.Where(x=>((Item)x).Value.ToString("F4",CultureInfo.InvariantCulture).StartsWith(prefix,StringComparison.Ordinal)).ToArray();
        nm.BeginUpdate();
        try{
            nm.Items.Clear();nm.Items.AddRange(matches);
            nm.DroppedDown=matches.Length>0;
            nm.SelectedIndex=-1;nm.Text=text;nm.SelectionStart=Math.Min(caret,text.Length);nm.SelectionLength=0;
        }finally{nm.EndUpdate();}
        library.Text=matches.Length==0?"Valeur manuelle • aucune raie correspondante":matches.Length+" raie(s) • effacez pour tout afficher";
        Cursor.Current=Cursors.Default;
    }
    async Task LoadChoices(){
        try{
            string file=Path.Combine(Path.GetDirectoryName(typeof(QuickDialog).Assembly.Location),"NIST-ASD-5.12","raies.txt");
            var ranges=inputs.Select(i=>new[]{i.Wavelengths.Skip(8).Take(2033).Min(),i.Wavelengths.Skip(8).Take(2033).Max()}).ToArray();
            var result=await Task.Run(()=>{
                var dict=new Dictionary<string,object[]>(StringComparer.OrdinalIgnoreCase);
                foreach(var group in NistCatalog.Get(file,true).Entries.Where(e=>ranges.Any(r=>e.Nm>=r[0]&&e.Nm<=r[1])).GroupBy(e=>e.Element)){
                    var sorted=group.OrderByDescending(e=>e.ReferenceIntensity).GroupBy(e=>new{nm=Math.Round(e.Nm,4),e.Ion}).Select(g=>g.First()).ToArray();
                    dict[group.Key]=sorted.Take(10).Concat(sorted.Skip(10).OrderBy(e=>e.Nm))
                        .Select(e=>(object)new Item{Value=e.Nm,Ion=e.Element+" "+new string('I',e.Ion)}).ToArray();
                }
                return dict;
            });
            if(IsDisposed||Disposing)return;
            catalog=result;
            symbol.Items.AddRange(result.Keys.OrderBy(x=>x).Cast<object>().ToArray());
            symbol.TextChanged+=delegate{ChangeElement();};
            nm.TextUpdate+=delegate{FilterLines();};
            ChangeElement();
        }catch(Exception ex){
            if(!IsDisposed)library.Text="NIST indisponible • saisie manuelle";
            Debug.WriteLine(ex.Message);
        }finally{
            if(!IsDisposed)symbol.Enabled=nm.Enabled=add.Enabled=true;
        }
    }
    public QuickDialog(CalibratedInput[] inputs,int width,int height,bool zig){
        this.inputs=inputs;nx=width;ny=height;reverse=zig;
        Text="Cartographie élémentaire rapide  ·  "+nx+" × "+ny+"  ·  Zigzag "+(zig?"activé":"désactivé");
        Font=new Font("Segoe UI",10);StartPosition=FormStartPosition.CenterParent;
        BackColor=ReaderTheme.Canvas;ForeColor=ReaderTheme.Ink;MinimumSize=new Size(850,610);
        ClientSize=new Size(Math.Min(1180,Screen.PrimaryScreen.WorkingArea.Width-40),Math.Min(800,Screen.PrimaryScreen.WorkingArea.Height-70));
        var footer=new Panel{Dock=DockStyle.Bottom,Height=52,Padding=new Padding(4)};
        cancel.Dock=save.Dock=DockStyle.Right;cancel.Enabled=save.Enabled=false;
        createReport.Dock=DockStyle.Right;
        ReaderTheme.Style(createReport,true);
        createReport.Enabled=false;
        createReport.Click+=delegate{ShowReport();};
        footer.Controls.Add(state);footer.Controls.Add(createReport);footer.Controls.Add(cancel);footer.Controls.Add(save);
        var right=new Panel{Dock=DockStyle.Fill,Padding=new Padding(8)};
        overview.Columns.Add("Cible (nm)",164);overview.Columns.Add("Canal (nm)",105);overview.Columns.Add("Voie",134);overview.Columns.Add("Fichier",95);
        tabs.Controls.Add(view);tabs.Controls.Add(scaleBar);
        scaleBar.Paint+=delegate(object sender,PaintEventArgs e){
            int i=choice.SelectedIndex;
            if(i<0||i>=colors.Count)return;
            var ramp=ElementColors.Ramp(colors[i]);
            int w=scaleBar.Width-202;
            for(int j=0;j<w;j++)using(var pen=new Pen(Color.FromArgb(ramp[j*255/w])))e.Graphics.DrawLine(pen,100+j,8,100+j,26);
            string[] ends=bounds[i].Split('|');
            e.Graphics.DrawString(ends[0],Font,Brushes.Black,6,6);
            e.Graphics.DrawString(ends[1],Font,Brushes.Black,scaleBar.Width-96,6);
        };tabs.Controls.Add(caption);tabs.Controls.Add(choice);
        choice.SelectedIndexChanged+=delegate{
            int i=choice.SelectedIndex;
            if(i>=0){view.Image=images[i];caption.Text=notes[i];scaleBar.Invalidate();}
        };
        right.Controls.Add(tabs);right.Controls.Add(overview);right.Controls.Add(hint);right.Controls.Add(bar);
        panel.Dock=DockStyle.Fill;
        left.Controls.Add(panel);
        Controls.Add(right);Controls.Add(left);Controls.Add(footer);
        Caption("1   Raies à cartographier");
        panel.Controls.Add(lines);
        symbol.Text="";nm.Text="";
        symbol.Enabled=nm.Enabled=add.Enabled=false;
        panel.Controls.Add(Row(new Label{Width=82,Height=20,Text="Élément"},new Label{Width=195,Height=20,Text="Longueur d’onde (nm)"}));
        panel.Controls.Add(Row(symbol,nm,add));
        library.Text="Chargement des raies NIST…";
        panel.Controls.Add(library);
        Shown+=delegate{Loading=LoadChoices();};
        Button remove=Btn("Retirer la ligne"),none=Btn("Décocher tout");
        panel.Controls.Add(Row(remove,none));
        remove.Click+=delegate{if(lines.SelectedIndex>=0)lines.Items.RemoveAt(lines.SelectedIndex);};
        none.Click+=delegate{for(int j=0;j<lines.Items.Count;j++)lines.SetItemChecked(j,false);};
        add.Click+=delegate{
            double value;
            var picked=nm.SelectedItem as Item;
            string name=symbol.Text.Trim();
            if(name.Length>0)name=char.ToUpperInvariant(name[0])+name.Substring(1).ToLowerInvariant();
            if(!System.Text.RegularExpressions.Regex.IsMatch(name,"^[A-Z][a-z]?$") ||
                !double.TryParse(nm.Text.Split('·')[0].Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value) || value<=0){
                state.Text="Indiquez un symbole et une longueur d’onde en nm.";return;
            }
            if(picked!=null && nm.Text==picked.ToString())value=picked.Value;
            library.Text="Canal sélectionné pour "+name;
            if(!Add(name,value)){MessageBox.Show(this,"Raie hors bande ou trop proche du bord de la voie.","Sélection des raies");return;}
            else state.Text="Vérifiez la position du canal avant le calcul.";
        };
        Caption("2   Couleurs et traitement");
        palette.Items.AddRange(new object[]{"Par élément • pleine résolution","Par élément • moyenne 10 × 10","Orange classique • pleine résolution"});
        palette.SelectedIndex=0;
        panel.Controls.Add(palette);
        panel.Controls.AddRange(new Control[]{bg,keep,disk,multi});
        Caption("3   Référence pour la division");
        panel.Controls.Add(referenceBox);
        panel.Controls.Add(Row(new Label{Text="Minimum (coups)",AutoSize=true,Padding=new Padding(0,5,0,0)},floor));
        cacheTip.SetToolTip(disk,"Réutilise les canaux après fermeture du lecteur. Dossier : "+engine.CacheDirectory);
        var suggest=Option("Proposer un seuil au calcul (Otsu)",false);
        panel.Controls.Add(suggest);
        floor.Enabled=suggest.Enabled=false;
        SyncReferences();
        referenceBox.SelectedIndexChanged+=delegate{
            floor.Enabled=suggest.Enabled=ReferenceTarget!=null;
            if(updatingReferences)return;
            floor.Value=1;
            if(ReferenceTarget==null)hint.Text="Sans division. Les intensités sont affichées en coups.";
            else hint.Text="Division par "+ReferenceLabel+". Ajustez le minimum selon le bruit de cette raie.";
            if(images.Count>0)state.Text="Relancez le calcul pour appliquer la nouvelle référence.";
        };
        var compare=Btn("Comparer les normalisations…");
        cacheTip.SetToolTip(compare,"Comparaison avec une ou deux références et des seuils manuels sur les raies cochées.");
        panel.Controls.Add(compare);
        compare.Click+=async delegate{await CompareMaps();};
        suggest.CheckedChanged+=delegate{autoThreshold=suggest.Checked;};

        Button preview=Btn("Aperçu"),go=Btn("Calculer les cartes");
        ReaderTheme.Style(go,true);var actions=Row(preview,go);
        actions.Dock=DockStyle.Bottom;actions.Padding=new Padding(12,5,0,6);left.Controls.Add(actions);
        lines.ItemCheck+=delegate{if(IsHandleCreated)BeginInvoke(new Action(Overview));};
        remove.Click+=delegate{Overview();};add.Click+=delegate{Overview();};
        Overview();
        var clear=Btn("Libérer la RAM");
        panel.Controls.Add(clear);clear.Click+=delegate{engine.Clear();state.Text="Mémoire du calcul libérée.";};
        var purge=Btn("Vider le cache disque");
        panel.Controls.Add(purge);purge.Click+=delegate{
            try{long bytes=engine.ClearDisk();state.Text=string.Format("Cache disque effacé ({0:N1} Mo) et RAM libérée.",bytes/1e6);}
            catch(Exception ex){state.Text="Cache non effacé : "+ex.Message;}
        };
        hint.Text="Choisissez un élément, puis une raie et cliquez sur Ajouter. Ajoutez aussi vos références pour comparer les rapports.";
        Overview();
        cancel.Click+=delegate{if(active!=null)active.Cancel();};
        save.Click+=delegate{Export();};
        preview.Click+=async delegate{await Run(true);};go.Click+=async delegate{await Run(false);};
        FormClosing+=delegate(object sender,FormClosingEventArgs e){if(active!=null){active.Cancel();e.Cancel=true;}};
        FormClosed+=delegate{ClearImages();engine.Clear();cacheTip.Dispose();};
    }
    Target FindTarget(string name,double value){
        double best=double.MaxValue;
        var target=new Target{Name=name,Nm=value};
        foreach(var input in inputs){
            var w=input.Wavelengths;
            if(value<w.Min()||value>w.Max())continue;
            int k=Enumerable.Range(0,w.Length).OrderBy(i=>Math.Abs(w[i]-value)).First();
            double delta=Math.Abs(w[k]-value);
            if(k>=8 && k<2041 && delta<best){
                best=delta;target.Finding=new Evidence.Finding{Pixel=k,Input=input};
            }
        }
        return target.Finding==null?null:target;
    }
    bool Add(string name,double value){
        var target=FindTarget(name,value);
        if(target==null)return false;
        int existing=lines.Items.Cast<Target>().ToList().FindIndex(t=>t.Finding.Input==target.Finding.Input&&t.Finding.Pixel==target.Finding.Pixel);
        if(existing>=0){
            if(lines.GetItemChecked(existing)){
                lines.SelectedIndex=existing;
                library.Text="Même canal que "+lines.Items[existing].ToString();
                return true;
            }
            lines.Items[existing]=target;lines.SetItemChecked(existing,true);lines.SelectedIndex=existing;return true;
        }
        lines.Items.Add(target,true);if(IsHandleCreated)lines.SelectedIndex=lines.Items.Count-1;return true;
    }
    void Overview(){
        if(IsDisposed || Disposing)return;
        SyncReferences();
        overview.Items.Clear();
        foreach(Target t in lines.CheckedItems){
            var f=t.Finding;
            overview.Items.Add(new ListViewItem(new[]{t.ToString(),f.Input.Wavelengths[f.Pixel].ToString("F4"),f.Input.Name,(new FileInfo(f.Input.Path).Length/1e9).ToString("F1")+" Go"}));
        }
        if(lines.CheckedItems.Count==0){state.Text="Ajoutez une raie pour commencer.";return;}
        if(images.Count==0){
            var unique=lines.CheckedItems.Cast<Target>().Select(t=>t.Finding.Input.Path).Distinct().ToArray();
            state.Text=string.Format("{0} voie(s) à lire une seule fois  ·  {1:F1} Go hors cache",unique.Length,unique.Sum(s=>new FileInfo(s).Length)/1e9);
        }
    }
    void ClearImages(){
        snapshot=null;engine.Numeric=null;view.Image=null;choice.Items.Clear();notes.Clear();colors.Clear();bounds.Clear();
        foreach(var bmp in images)bmp.Dispose();
        images.Clear();
    }
    internal static Bitmap[] CompareChannels(QuickEngine worker,Evidence.Finding[] targets,string[] names,
        int w,int h,bool zig,int[] refs,int[] minima,int block,out string[] summaries){
        if(refs.Length<1 || refs.Length>2 || refs.Length>=targets.Length || refs.Distinct().Count()!=refs.Length ||
           refs.Any(i=>i<0 || i>=targets.Length) || minima.Length!=refs.Length || minima.Any(v=>v<1) ||
           block<1 || block>Math.Min(w,h))throw new ArgumentException("Vérifiez les références, les seuils et la taille de bloc.");
        worker.Average=block>1;worker.BlockSize=block;worker.Elements=names;worker.Step=1;
        worker.Reference=-1;worker.ConfirmFloor=null;
        worker.NumericOnly=true;
        try{worker.Build(targets,new double[targets.Length],w,h,zig,SpectrumFormat.U16);}
        finally{worker.NumericOnly=false;}
        var data=worker.Numeric;
        var sums=worker.BlockSums;
        worker.BlockSums=null;
        int cols=(w-1)/block+1,rows=(h-1)/block+1,n=cols*rows;
        var mask=new bool[n];
        for(int j=0;j<n;j++){
            mask[j]=true;
            for(int k=0;k<refs.Length;k++)
                if(!(sums==null ? data[refs[k]][j]>=minima[k] : sums[refs[k]][j]>=minima[k]*block*block))mask[j]=false;
        }
        if(!mask.Any(v=>v))throw new InvalidOperationException("Masque commun vide. Vérifiez les seuils, la taille de bloc et les raies.");
        var result=new List<Bitmap>();
        var info=new List<string>();
        try{
            foreach(int i in Enumerable.Range(0,names.Length).Except(refs)){
                worker.Token.ThrowIfCancellationRequested();
                int gap=Math.Max(1,Math.Min(8,cols/8));
                var sheet=new Bitmap(checked((refs.Length+1)*cols+gap*refs.Length),rows);
                result.Add(sheet);
                using(var g=Graphics.FromImage(sheet))g.Clear(Color.White);
                var sort=new double[n];
                int count=0;
                for(int j=0;j<n;j++)if(mask[j] && !float.IsNaN(data[i][j]))count++;
                string detail=string.Format("{0:N0}/{1:N0} blocs valides",count,n);
                for(int mode=0;mode<=refs.Length;mode++){
                    worker.Token.ThrowIfCancellationRequested();
                    var values=data[i];
                    if(mode>0){
                        int refId=refs[mode-1];
                        values=new float[n];
                        for(int j=0;j<n;j++)
                            values[j]=!mask[j]?float.NaN:sums==null?data[i][j]/data[refId][j]:(float)(sums[i][j]/sums[refId][j]);
                    }
                    int pos=0;
                    for(int j=0;j<n;j++)if(mask[j] && !float.IsNaN(data[i][j]))
                        sort[pos++]=values[j];
                    Array.Sort(sort,0,count);
                    double median=count==0?0:(sort[count/2]+sort[(count-1)/2])/2;
                    detail+="   ·   "+(median>0?median.ToString("G5"):"médiane indisponible");
                    var rect=new Rectangle(mode*(cols+gap),0,cols,rows);
                    var bits=sheet.LockBits(rect,System.Drawing.Imaging.ImageLockMode.WriteOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try{
                        int[] row=new int[cols];
                        for(int y=0;y<rows;y++){
                            worker.Token.ThrowIfCancellationRequested();
                            for(int x=0;x<cols;x++){
                                int j=y*cols+x;
                                double relative=mask[j] && median>0?values[j]/median:double.NaN;
                                row[x]=RelativeColor(relative).ToArgb();
                            }
                            System.Runtime.InteropServices.Marshal.Copy(row,0,IntPtr.Add(bits.Scan0,y*bits.Stride),cols);
                        }
                    }finally{sheet.UnlockBits(bits);}
                }
                info.Add(detail);
            }
            summaries=info.ToArray();
            return result.ToArray();
        }catch{foreach(var bmp in result)bmp.Dispose();throw;}
    }
    static readonly int[,] relativeStops={{45,43,113},{36,100,159},{38,161,151},{154,211,90},{255,231,55}};
    static Color RelativeColor(double x){
        if(double.IsNaN(x))return Color.FromArgb(220,224,230);
        double t=Math.Max(0,Math.Min(4,(x-.6)*5));
        int k=Math.Min(3,(int)t),rgb=0;
        for(int c=0;c<3;c++)
            rgb=(rgb<<8)+(int)(relativeStops[k,c]+(t-k)*(relativeStops[k+1,c]-relativeStops[k,c]));
        return Color.FromArgb(unchecked((int)0xff000000)|rgb);
    }
    async Task CompareMaps(){
        if(active!=null)return;
        var selected=lines.CheckedItems.Cast<Target>().ToArray();
        if(selected.Length<2 || selected.Length>24){
            MessageBox.Show(this,"Cochez 2 à 24 raies, dont au moins une cible et une référence.","Comparaison");return;
        }
        int[] refs,minima;
        int block;
        using(var setup=new Form{Text="Comparer les normalisations",Font=Font,StartPosition=FormStartPosition.CenterParent,
            ClientSize=new Size(525,302),AutoScaleMode=AutoScaleMode.Font,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
            var box=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(15),FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
            setup.Controls.Add(box);
            box.Controls.Add(new Label{AutoSize=true,Text="Les autres raies cochées seront les cibles à cartographier."});
            box.Controls.Add(new Label{AutoSize=true,Text="Références                                      Minimum (coups)"});
            var selectors=new ComboBox[2];var thresholds=new NumericUpDown[2];
            for(int i=0;i<2;i++){
                var pick=selectors[i]=new ComboBox{Width=253,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Référence "+(i+1)};
                var limit=thresholds[i]=new NumericUpDown{Minimum=1,Maximum=65535,Width=100,Value=1};
                pick.Items.Add(i==0?"Choisir la référence":"Sans seconde référence");
                pick.Items.AddRange(selected);
                pick.SelectedIndexChanged+=delegate{
                    limit.Enabled=pick.SelectedIndex>0;
                    limit.Value=pick.SelectedItem==ReferenceTarget?floor.Value:1;
                };
                pick.SelectedIndex=i==0?Array.IndexOf(selected,ReferenceTarget)+1:0;
                pick.Enabled=i==0 || selected.Length>2;
                box.Controls.Add(Row(pick,limit));
            }
            var bin=new NumericUpDown{Minimum=1,Maximum=Math.Min(100,Math.Min(nx,ny)),Width=70};
            bin.Value=palette.SelectedIndex==1?Math.Min(10,bin.Maximum):1;
            box.Controls.Add(Row(new Label{Text="Côté du bloc (1 = pleine résolution)",AutoSize=true},bin));
            box.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(460,0),Text="Seuils manuels sur les moyennes. Ajustez-les au bruit de chaque référence. Les blocs incomplets sont masqués."});
            var ok=Btn("Comparer");var back=Btn("Annuler");
            back.DialogResult=DialogResult.Cancel;
            ok.Click+=delegate{
                if(selectors[0].SelectedIndex<1 || selectors[0].SelectedIndex==selectors[1].SelectedIndex){
                    MessageBox.Show(setup,"Choisissez une première référence et, si nécessaire, une seconde différente.");return;
                }
                setup.DialogResult=DialogResult.OK;
            };
            box.Controls.Add(Row(ok,back));setup.AcceptButton=ok;setup.CancelButton=back;
            if(setup.ShowDialog(this)!=DialogResult.OK)return;
            refs=selectors.Where(c=>c.SelectedIndex>0).Select(c=>c.SelectedIndex-1).ToArray();
            minima=thresholds.Take(refs.Length).Select(c=>(int)c.Value).ToArray();
            block=(int)bin.Value;
        }
        var indices=Enumerable.Range(0,selected.Length).Except(refs).ToArray();
        var names=selected.Select(t=>t.Name).ToArray();
        var findings=selected.Select(t=>t.Finding).ToArray();
        var source=active=new CancellationTokenSource();
        var worker=engine;
        worker.Token=source.Token;worker.DiskEnabled=disk.Checked;worker.Multi=multi.Checked;
        worker.Background=bg.Checked;worker.Keep=keep.Checked;
        var progress=new Progress<int>(v=>{if(active==source)bar.Value=v;});
        worker.Progress=v=>((IProgress<int>)progress).Report(v);
        left.Enabled=false;cancel.Enabled=true;bar.Value=0;state.Text="Comparaison des raies cochées…";
        string description="Sans division   |   "+string.Join("   |   ",refs.Select((i,k)=>"/ "+selected[i]+" (≥ "+minima[k]+")"))+
            Environment.NewLine+"Blocs "+block+" × "+block+"   ·   "+(worker.Background?"Fond local ±7":"Signal brut")+"   ·   Seuils en coups";
        string[] summaries=null;
        Bitmap[] sheets=null;
        try{
            sheets=await Task.Run(()=>CompareChannels(worker,findings,names,nx,ny,reverse,refs,minima,block,out summaries));
            worker.Numeric=null;
            source.Token.ThrowIfCancellationRequested();
            state.Text="Comparaison terminée";cancel.Enabled=false;
            using(var form=new Form{Text="Comparaison des normalisations",StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(740,790),MinimumSize=new Size(590,480),Font=Font}){
                var select=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList};
                foreach(int i in indices)select.Items.Add(selected[i].ToString());
                var picture=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.White};
                var legend=new Label{Dock=DockStyle.Top,Height=88,TextAlign=ContentAlignment.MiddleCenter};
                var scale=new Panel{Dock=DockStyle.Bottom,Height=54};
                scale.Paint+=delegate(object o,PaintEventArgs e){
                    int x=(scale.Width-400)/2;
                    for(int j=0;j<400;j++)using(var pen=new Pen(RelativeColor(.6+.8*j/399)))e.Graphics.DrawLine(pen,x+j,4,x+j,16);
                    e.Graphics.DrawString("0,6             1 × médiane de chaque carte             1,4",Font,Brushes.Black,x,20);
                };
                var export=Btn("Exporter les comparaisons en PNG…");export.Dock=DockStyle.Bottom;
                export.Click+=delegate{
                    using(var picker=new FolderBrowserDialog()){
                        if(picker.ShowDialog(form)!=DialogResult.OK)return;
                        try{
                            string path=Path.Combine(picker.SelectedPath,"Comparaison-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                            Directory.CreateDirectory(path);
                            for(int i=0;i<sheets.Length;i++)sheets[i].Save(Path.Combine(path,select.Items[i]+"_comparaison.png"),System.Drawing.Imaging.ImageFormat.Png);
                            File.WriteAllText(Path.Combine(path,"Legende.txt"),description+Environment.NewLine+nx+" × "+ny+" · zigzag "+(reverse?"oui":"non")+Environment.NewLine+
                                "Bleu à jaune : 0,6 à 1,4 fois la médiane de chaque carte. Gris : hors masque ou médiane nulle."+Environment.NewLine+
                                string.Join(Environment.NewLine,selected.Select(t=>t+" · "+t.Finding.Input.Name+" · canal "+t.Finding.Input.Wavelengths[t.Finding.Pixel].ToString("F4")+" nm"))+
                                Environment.NewLine+"Couverture et médianes de gauche à droite"+Environment.NewLine+
                                string.Join(Environment.NewLine,indices.Select((idx,k)=>selected[idx]+" · "+summaries[k])));
                            MessageBox.Show(form,path,"Comparaisons enregistrées");
                        }catch(Exception ex){MessageBox.Show(form,ex.Message,"Export PNG");}
                    }
                };
                select.SelectedIndexChanged+=delegate{picture.Image=sheets[select.SelectedIndex];legend.Text=description+Environment.NewLine+"Médianes · "+summaries[select.SelectedIndex];};
                form.Controls.AddRange(new Control[]{picture,legend,select,scale,export});
                select.SelectedIndex=0;
                form.ShowDialog(this);
            }
        }catch(OperationCanceledException){state.Text="Comparaison annulée.";}
        catch(Exception ex){state.Text="Comparaison interrompue.";MessageBox.Show(this,ex.GetBaseException().Message,"Comparer les normalisations");}
        finally{
            if(sheets!=null)foreach(var sheet in sheets)sheet.Dispose();
            active=null;source.Dispose();left.Enabled=true;cancel.Enabled=false;worker.BlockSize=10;worker.Numeric=null;worker.BlockSums=null;worker.Progress=null;
        }
    }
    bool autoThreshold;
    bool ValidateFloor(int proposed,int current,int future,int all,int validCount){
        return (bool)Invoke(new Func<bool>(delegate{
            if(active==null || active.IsCancellationRequested)return false;
            if(proposed==0){
                MessageBox.Show(this,"Pas de séparation nette ou moins de 100 mesures valides. Seuil manuel conservé.","Seuil · "+ReferenceLabel);
                return false;
            }
            string text=string.Format("Couverture actuelle à {0} coups · {1:P1}\nProposition à {2} coups · {3:P1}\n\nMéthode d’Otsu sur {4:N0} valeurs valides. Ce seuil exploratoire ne mesure pas le bruit. Une référence faible peut amplifier les rapports.\n\nAppliquer ce seuil à ce calcul ?",floor.Value,current/(double)all,proposed,future/(double)all,validCount);
            return MessageBox.Show(this,text,"Validation du seuil",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }));
    }
    async Task Run(bool sample){
        if(active!=null)return;
        var list=lines.CheckedItems.Cast<Target>().ToArray();
        if(list.Length<1 || list.Length>24){state.Text="Cochez entre 1 et 24 raies.";return;}
        bool normalize=ReferenceTarget!=null;
        int iron=normalize?Array.IndexOf(list,ReferenceTarget):-1;
        if(normalize && (iron<0||list.Length<2)){state.Text="Cochez "+ReferenceLabel+" et au moins une autre raie.";return;}
        engine.Elements=palette.SelectedIndex==2?null:list.Select(t=>t.Name).ToArray();
        engine.Average=palette.SelectedIndex==1&&!sample;
        if(engine.Average&&Math.Min(nx,ny)<10){state.Text="Grille trop petite pour une moyenne 10 × 10.";return;}
        engine.Reference=normalize?iron:-1;engine.Floor=(int)floor.Value;
        engine.ConfirmFloor=autoThreshold && normalize ? new Func<int,int,int,int,int,bool>(ValidateFloor):null;
        engine.Background=bg.Checked;engine.Keep=keep.Checked;engine.Multi=multi.Checked;engine.DiskEnabled=disk.Checked;
        engine.Step=sample?Math.Max(1,Math.Min(32,Math.Min(nx,ny)/16)):1;
        active=new CancellationTokenSource();engine.Token=active.Token;
        var source=active;int last=-1;
        var progress=new Progress<int>(v=>{if(active==source){bar.Value=v;state.Text="Calcul  ·  "+v+" %";}});
        engine.Progress=v=>{if(last!=v){last=v;((IProgress<int>)progress).Report(v);}};
        try{
        left.Enabled=false;cancel.Enabled=true;save.Enabled=createReport.Enabled=false;bar.Value=0;
        ClearImages();tabs.Visible=false;overview.Visible=true;Overview();state.Text="Préparation des cartes…";
        hint.Text="Lecture des canaux sélectionnés. Les fichiers d’origine restent inchangés.";
            var watch=Stopwatch.StartNew();
            double[] scales=new double[list.Length];
            var findings=list.Select(t=>t.Finding).ToArray();
            var maps=await Task.Run(()=>engine.Build(findings,scales,nx,ny,reverse,SpectrumFormat.U16));
            watch.Stop();images.AddRange(maps);
            string mode=sample?"Aperçu • un point sur "+engine.Step+" par axe":engine.Average?"Blocs de 10 × 10":"Pleine résolution";
            mode+=engine.Elements==null?" • Orange P99":" • Couleurs P2–P98";
            if(engine.AppliedFloor)mode+=" • seuil Otsu validé";
            string summary=string.Format("{0:F2} s · DAT {1:N1} Mo · RAM {2} · disque {3}/{4}",watch.Elapsed.TotalSeconds,engine.BytesRead/1e6,engine.Hits,engine.DiskHits,list.Length);
            cacheTip.SetToolTip(state,string.Format("Cache disque : {0:N1} Mo lus, {1:N1} Mo écrits.\r\n{2}\r\n{3}",engine.CacheBytesRead/1e6,engine.CacheBytesWritten/1e6,engine.CacheDirectory,engine.CacheMessage??""));
            report=Text+Environment.NewLine+mode+" • "+summary+Environment.NewLine+
                (bg.Checked?"Fond local ±7 canaux":"Intensités brutes")+
                (normalize?" • référence "+ReferenceLabel+", minimum "+engine.Floor+" coups":"")+Environment.NewLine;
            for(int i=0;i<list.Length;i++){
                var t=list[i];var f=t.Finding;bool normalized=normalize&&i!=iron;
                string label=t+(normalized?" / "+ReferenceLabel:"");
                string note=string.Format("{0}   ·   canal {1:F4} nm   ·   {2}   ·   échelle {5:G5} – {3:G5} {4}",
                    label,f.Input.Wavelengths[f.Pixel],f.Input.Name,scales[i],normalized?"(rapport)":"coups",engine.Low[i]);
                colors.Add(engine.Elements==null?"orange":t.Name);
                bounds.Add(engine.Low[i].ToString("G5")+"|"+scales[i].ToString("G5"));
                if(double.IsNaN(scales[i])){note=label+" • Aucun point valide. Vérifiez le seuil de référence.";bounds[i]="—|—";}
                if(normalized){
                    int valid=engine.Numeric[i].Count(v=>!float.IsNaN(v));
                    string coverage=string.Format("{0:P1} valides · ",valid/(double)engine.Numeric[i].Length);
                    note=coverage+note;
                }
                report+=note+Environment.NewLine;
                notes.Add(note);choice.Items.Add(label);
            }
            hint.Text=mode+"   ·   "+(bg.Checked?"Fond corrigé":"Signal brut")+"   ·   Clair = signal élevé. Gris = donnée absente ou masquée. Molette pour zoomer.";
            overview.Visible=false;tabs.Visible=true;choice.SelectedIndex=0;view.Image=images[0];caption.Text=notes[0];scaleBar.Invalidate();view.Refresh();state.Text=summary;save.Enabled=true;bar.Value=100;
            if(normalize){
                int firstRatio=iron==0?1:0;
                var values=engine.Numeric[firstRatio];
                double valid=values.Count(v=>!float.IsNaN(v))/(double)values.Length;
                hint.Text=string.Format("{0} · minimum {1} coups · {2:P1} valides pour {3}. ",ReferenceLabel,engine.Floor,valid,list[firstRatio])+
                    (valid<.1?"Peu de points valides. Vérifiez le seuil et la carte de référence.":"Gris = donnée absente ou masquée.");
            }
            snapshot=new MapReport{Width=nx,Height=ny,Reverse=reverse,Mode=mode,Step=engine.Average?10:engine.Step,
                Background=engine.Background,Floor=engine.Floor,Reference=engine.Reference,
                Maps=images.ToArray(),Values=engine.Numeric,Min=engine.Low,Max=scales,Colors=colors.ToArray(),
                Names=list.Select(t=>t.Name).ToArray(),Lines=list.Select(t=>t.Nm).ToArray(),
                Channels=findings.Select(f=>f.Input.Wavelengths[f.Pixel]).ToArray(),
                Devices=findings.Select(f=>f.Input.Name).ToArray()};
            createReport.Enabled=true;
        }catch(OperationCanceledException){state.Text="Calcul annulé.";hint.Text="Vous pouvez modifier la sélection et relancer le calcul.";}
        catch(Exception ex){state.Text="Calcul interrompu.";hint.Text=ex.GetBaseException().Message;}
        finally{active=null;source.Dispose();left.Enabled=true;cancel.Enabled=false;}
    }
    void Export(){
        using(var chooser=new FolderBrowserDialog{Description="Choisissez le dossier où créer la série de cartes et son relevé."}){
            if(chooser.ShowDialog(this)!=DialogResult.OK)return;
            try{
                string folder=Path.Combine(chooser.SelectedPath,"Cartes-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                Directory.CreateDirectory(folder);
                for(int i=0;i<images.Count;i++){
                    string label=choice.Items[i].ToString().Replace(" / ","_sur_").Replace("   ","_");
                    images[i].Save(Path.Combine(folder,label+".png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                File.WriteAllText(Path.Combine(folder,"Parametres.txt"),report,System.Text.Encoding.UTF8);
                state.Text="Cartes enregistrées dans "+folder;
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"Export impossible");}
        }
    }
}


static class ElementColors
{
    public static int[] Ramp(string name)
    {
        int[] stops=name=="Ni"?new[]{0x0a1527,0x1c507c,0x13a4b0,0x84dfb5,0xfff8cb}:
            name=="Mn"?new[]{0x0a1527,0x562d78,0xbe4458,0xf99b35,0xfff8cb}:
            name=="Fe"?new[]{0x0a1527,0xf2f1de}:
            name=="orange"?new[]{0,0xff7f00}:new[]{0x0a1527,0x53459b,0x238ab3,0x76ce99,0xffef99};
        int[] lut=new int[256];
        for(int i=0;i<256;i++){
            int t=i*(stops.Length-1),k=Math.Min(stops.Length-2,t/255),f=t-255*k;
            int color=unchecked((int)0xff000000);
            for(int shift=0;shift<=16;shift+=8)
                color|=((((stops[k]>>shift)&255)*(255-f)+((stops[k+1]>>shift)&255)*f)/255)<<shift;
            lut[i]=color;
        }
        return lut;
    }
    public static Bitmap Draw(float[] values,int w,int h,string element,double[] low,double[] high,int index)
    {
        int stride=Math.Max(1,values.Length/250000);
        var sample=new List<float>();
        var random=new Random(170);
        for(int p=0;p<values.Length;p+=stride){
            int j=stride==1?p:p+random.Next(Math.Min(stride,values.Length-p));
            if(!float.IsNaN(values[j]))sample.Add(values[j]);
        }
        if(sample.Count==0 && stride>1)foreach(float v in values)if(!float.IsNaN(v))sample.Add(v);
        sample.Sort();
        double a=0,b=1;
        if(sample.Count>0){
            a=sample[(sample.Count-1)*2/100];b=sample[(sample.Count-1)*98/100];
            if(b<=a){a=0;b=Math.Max(.000001,sample[sample.Count-1]);}
        }else a=b=double.NaN;
        low[index]=a;high[index]=b;
        var ramp=Ramp(element);
        var bmp=new Bitmap(w,h);
        try{
            var data=bmp.LockBits(new Rectangle(0,0,w,h),System.Drawing.Imaging.ImageLockMode.WriteOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try{
                var row=new int[w];
                for(int y=0;y<h;y++){
                    for(int x=0;x<w;x++){
                        float v=values[y*w+x];
                        row[x]=float.IsNaN(v)?Color.Silver.ToArgb():ramp[(int)Math.Max(0,Math.Min(255,(v-a)*255/(b-a)))];
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row,0,IntPtr.Add(data.Scan0,y*data.Stride),w);
                }
            }finally{bmp.UnlockBits(data);}
            return bmp;
        }catch{bmp.Dispose();throw;}
    }
}
