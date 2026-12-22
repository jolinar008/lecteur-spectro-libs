using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class QuickDialog
{
    readonly Button createReport=Btn("Générer un rapport");
    MapReport snapshot;
    void ShowReport(){
        if(snapshot==null||active!=null)return;
        var folder=Directory.GetParent(inputs[0].Path);
        var sample=inputs.Length>1 && folder.Parent!=null?folder.Parent.Name:folder.Name;
        using(var form=new ReportForm(snapshot,sample))form.ShowDialog(this);
    }
}

sealed class ReportForm:Form
{
    readonly TextBox sample=new TextBox{MaxLength=60};
    readonly TextBox title=new TextBox{MaxLength=95};
    readonly TextBox comment=new TextBox{MaxLength=320,Multiline=true,ScrollBars=ScrollBars.Vertical};
    readonly CheckedListBox selection=new CheckedListBox{CheckOnClick=true,IntegralHeight=false};
    readonly CheckBox pdf=Format("PDF"),png=Format("PNG"),csv=Format("CSV");
    readonly Button export=new Button{Text="Créer les fichiers…",AutoSize=true};
    readonly Label status=new Label{AutoSize=true,MaximumSize=new Size(525,0),ForeColor=ReaderTheme.Muted};
    readonly MapReport data;
    bool busy;
    static CheckBox Format(string name){return new CheckBox{Text=name,AutoSize=true,Checked=true};}
    public ReportForm(MapReport report,string initial){
        data=report;
        Text="Générer un rapport • Lecteur Spectro 1.10.0";
        Font=new Font("Segoe UI",10);StartPosition=FormStartPosition.CenterParent;
        BackColor=Color.White;ForeColor=ReaderTheme.Ink;
        ClientSize=new Size(600,Math.Min(700,Screen.PrimaryScreen.WorkingArea.Height-90));
        MinimumSize=new Size(560,500);
        var box=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(17)};
        Controls.Add(box);
        Action<string,Control,int> field=(text,ctrl,h)=>{
            box.Controls.Add(new Label{Text=text,AutoSize=true,ForeColor=ReaderTheme.Accent,Margin=new Padding(3,8,0,2)});
            ctrl.Width=525;ctrl.Height=h;box.Controls.Add(ctrl);
        };
        sample.Text=initial.Substring(0,Math.Min(60,initial.Length));
        title.Text=data.Reference>=0?"Rapports à "+data.ReferenceText():"Cartographie des raies";
        field("Échantillon",sample,30);field("Titre du rapport",title,30);
        field("Cartes du dernier calcul • quatre par page",selection,134);
        for(int i=0;i<data.Maps.Length;i++)selection.Items.Add(data.Label(i)+"   ·   "+data.Devices[i]+(i==data.Reference?"   ·   référence":""),i!=data.Reference);
        field("Commentaire ou interprétation (facultatif)",comment,84);
        var formats=new FlowLayoutPanel{AutoSize=true};
        formats.Controls.AddRange(new Control[]{pdf,png,csv});
        field("Formats à enregistrer",formats,38);
        status.Text=data.Mode+" • CSV numérique avant mise en couleur";
        box.Controls.Add(status);ReaderTheme.Style(export,true);box.Controls.Add(export);
        FormClosing+=delegate(object sender,FormClosingEventArgs e){if(busy)e.Cancel=true;};
        export.Click+=async delegate{
            if(selection.CheckedIndices.Count==0||!(pdf.Checked||png.Checked||csv.Checked)||string.IsNullOrWhiteSpace(sample.Text)||string.IsNullOrWhiteSpace(title.Text)){
                status.Text="Renseignez le nom et le titre, puis cochez une carte et un format.";return;
            }
            using(var pick=new FolderBrowserDialog{Description="Choisissez le dossier dans lequel créer le rapport."}){
                if(pick.ShowDialog(this)!=DialogResult.OK)return;
                string path=Path.Combine(pick.SelectedPath,"Rapport-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                busy=true;box.Enabled=false;status.Text="Création du rapport en cours…";
                try{
                    await Generate(path);
                    MessageBox.Show(this,"Rapport enregistré dans "+path,"Export terminé");
                    status.Text="Rapport enregistré.";
                }catch(Exception ex){status.Text="Export interrompu. "+ex.GetBaseException().Message;}
                finally{busy=false;box.Enabled=true;}
            }
        };
    }
    internal Task Generate(string dir){
        var ids=selection.CheckedIndices.Cast<int>().ToArray();
        string name=sample.Text.Trim(),heading=title.Text.Trim(),text=comment.Text.Trim();
        bool a=pdf.Checked,b=png.Checked,c=csv.Checked;
        // The modal dialog prevents a new calculation while the export is running.
        var copy=data.Freeze(ids,a||b);
        return Task.Run(()=>{
            try{copy.Write(dir,name,heading,text,ids,a,b,c);}
            finally{foreach(var bmp in copy.Maps)if(bmp!=null)bmp.Dispose();}
        });
    }
}

sealed class MapReport
{
    public int Width,Height,Step,Reference;
    public bool Reverse,Background;
    public double Floor;
    public string Mode;
    public Bitmap[] Maps;
    public float[][] Values;
    public string[] Names,Devices,Colors;
    public double[] Lines,Channels,Min,Max;
    static readonly CultureInfo Fr=CultureInfo.GetCultureInfo("fr-FR");
    static string Num(double x){return x.ToString("0.0000",Fr);}
    bool Ratio(int i){return Reference>=0&&i!=Reference;}
    public string Label(int i){return Names[i]+" "+Num(Lines[i])+" nm"+(Ratio(i)?" / "+Names[Reference]:"");}
    public string ReferenceText(){return Reference<0?"":Names[Reference]+" "+Num(Lines[Reference])+" nm";}
    public MapReport Freeze(int[] ids,bool graphics){
        var copy=(MapReport)MemberwiseClone();
        copy.Maps=new Bitmap[Maps.Length];
        copy.mapWidth=Maps[0].Width;copy.mapHeight=Maps[0].Height;
        if(graphics)foreach(int i in ids)copy.Maps[i]=(Bitmap)Maps[i].Clone();
        return copy;
    }
    int mapWidth,mapHeight;
    public void Write(string dir,string name,string heading,string comment,int[] ids,bool pdf,bool png,bool csv){
        if(ids.Length==0)throw new InvalidOperationException("Sélection vide.");
        if(Directory.Exists(dir))throw new IOException("Le dossier existe déjà.");
        Directory.CreateDirectory(dir);
        string root=Path.Combine(dir,"Cartographie");
        int pages=(ids.Length+3)/4;
        if(pdf||png){
            using(var book=pdf?new ReportPdf(root+".pdf",pages):null){
                for(int k=0;k<pages;k++){
                    using(var page=Page(name,heading,comment,ids.Skip(4*k).Take(4).ToArray(),k+1,pages))
                    using(var encoded=new MemoryStream()){
                        page.Save(encoded,ImageFormat.Png);
                        byte[] bytes=encoded.ToArray();
                        if(png)File.WriteAllBytes(root+(pages>1?"-"+(k+1).ToString("00"):"")+".png",bytes);
                        if(pdf)book.Append(bytes,page.Width,page.Height);
                    }
                }
            }
        }
        if(csv)WriteCsv(root+".csv",ids);
    }
    void WriteCsv(string path,int[] ids){
        using(var file=new StreamWriter(path,false,new UTF8Encoding(true),1048576)){
            file.Write("X0;Y0");
            foreach(int i in ids){
                file.Write(";"+Names[i]+" "+Num(Lines[i])+" nm [canal "+Num(Channels[i])+" nm] "+(Ratio(i)?"/ "+ReferenceText():"(coups)"));
            }
            file.WriteLine();
            int w=mapWidth,h=mapHeight;
            var line=new StringBuilder(240);
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                line.Clear();line.Append(x*Step).Append(';').Append(y*Step);
                foreach(int i in ids){
                    float value=Values[i][y*w+x];
                    line.Append(';');
                    if(!float.IsNaN(value))line.Append(value.ToString("R",Fr));
                }
                file.WriteLine(line.ToString());
            }
        }
    }
    static void TextAt(Graphics g,string text,int x,int y,int w,int h,int size,bool bold=false,bool accent=false,bool right=false){
        using(var brush=new SolidBrush(accent?Color.FromArgb(0,104,104):Color.FromArgb(21,48,74)))
        using(var fmt=new StringFormat{Alignment=right?StringAlignment.Far:StringAlignment.Near}){
            for(int s=size;s>=20;s-=2){
                using(var font=new Font("Segoe UI",s,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel)){
                    if(g.MeasureString(text,font,w).Height>h && s>20)continue;
                    g.DrawString(text,font,brush,new RectangleF(x,y,w,h),fmt);break;
                }
            }
        }
    }
    Bitmap Page(string name,string heading,string comment,int[] ids,int page,int pages){
        var bmp=new Bitmap(2480,3508,PixelFormat.Format24bppRgb);
        bmp.SetResolution(300,300);
        using(var g=Graphics.FromImage(bmp)){
            g.Clear(Color.FromArgb(246,249,251));g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            TextAt(g,"LIBS     /     LECTEUR SPECTRO 1.10.0     /     "+DateTime.Now.ToString("dd.MM.yyyy"),105,74,1850,78,40,true,true);
            using(var stream=typeof(MapReport).Assembly.GetManifestResourceStream("LecteurSpectro.LogoILM.png"))
            if(stream!=null)using(var logo=Image.FromStream(stream)){
                int w=Math.Min(315,145*logo.Width/logo.Height);
                g.DrawImage(logo,2370-w,54,w,w*logo.Height/logo.Width);
            }
            TextAt(g,name,105,159,1870,86,52,true,true);
            TextAt(g,heading,100,258,2280,206,88,true);
            string details=Width+" × "+Height+" points   /   "+Mode+"   /   Zigzag "+(Reverse?"activé":"désactivé");
            TextAt(g,details,105,472,2270,72,43);
            TextAt(g,(Background?"Fond local soustrait (±7 canaux)":"Signal brut")+"   /   U16"+
                (Reference>=0?"   /   Référence "+ReferenceText()+" • canal "+Num(Channels[Reference])+" nm • seuil "+Floor+" coups":""),105,552,2270,72,36);
            bool narrow=mapHeight>=mapWidth*2;
            int cols=narrow?ids.Length:Math.Min(2,ids.Length);
            int rows=(ids.Length+cols-1)/cols,cw=2280/cols,ch=2190/rows;
            for(int j=0;j<ids.Length;j++){
                int i=ids[j],x=100+(j%cols)*cw+18,y=660+(j/cols)*ch;
                int w=cw-44;
                TextAt(g,Names[i]+" "+Num(Lines[i])+" nm",x,y,w,74,51,true);
                TextAt(g,"Canal "+Num(Channels[i])+" nm",x,y+79,w,56,36);
                TextAt(g,Devices[i]+"   /   "+(Ratio(i)?"rapport à "+Names[Reference]:"coups"),x,y+140,w,55,32,false,true);
                int area=ch-365;
                double zoom=Math.Min((double)w/Maps[i].Width,(double)area/Maps[i].Height);
                int iw=Math.Max(1,(int)(Maps[i].Width*zoom)),ih=Math.Max(1,(int)(Maps[i].Height*zoom));
                g.InterpolationMode=zoom>=1?InterpolationMode.NearestNeighbor:InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.Half;
                g.DrawImage(Maps[i],new Rectangle(x+(w-iw)/2,y+205+(area-ih)/2,iw,ih),0,0,Maps[i].Width,Maps[i].Height,GraphicsUnit.Pixel);
                int top=y+ch-132;
                int[] ramp=ElementColors.Ramp(Colors[i]);
                for(int k=0;k<256;k++)using(var brush=new SolidBrush(Color.FromArgb(ramp[k])))
                    g.FillRectangle(brush,x+k*w/256,top,(k+1)*w/256-k*w/256+1,32);
                if(double.IsNaN(Max[i]))TextAt(g,"Aucune valeur valide",x,top+41,w,64,32);
                else{
                    TextAt(g,Min[i].ToString("G5",Fr),x,top+41,w/2,64,36);
                    TextAt(g,Max[i].ToString("G5",Fr),x+w/2,top+41,w/2,64,36,false,false,true);
                }
            }
            TextAt(g,"Échelles individuelles. Gris = mesure absente ou masquée. Les intensités et rapports ne sont pas des concentrations.",105,2864,2270,113,36);
            if(comment.Length>0){
                TextAt(g,"COMMENTAIRE",105,3000,2240,64,36,true,true);
                TextAt(g,string.Join(" ",comment.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)),105,3074,2260,264,40);
            }
            TextAt(g,"Institut Lumière Matière     /     Cartographie élémentaire",105,3370,1960,66,34,true,true);
            TextAt(g,page+" / "+pages,2100,3370,265,68,34,true,false,true);
        }
        return bmp;
    }
}

// Embed the original RGB PNG scanlines in a PDF image stream without JPEG recompression.
sealed class ReportPdf:IDisposable
{
    readonly FileStream file;
    readonly List<long> offsets=new List<long>();
    int written;
    void Put(string s){byte[] b=Encoding.ASCII.GetBytes(s);file.Write(b,0,b.Length);}
    void Start(){offsets.Add(file.Position);Put(offsets.Count+" 0 obj\n");}
    public ReportPdf(string path,int count){
        file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        Put("%PDF-1.4\n");Start();Put("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Start();Put("<< /Type /Pages /Count "+count+" /Kids [");
        for(int i=0;i<count;i++)Put((3+3*i)+" 0 R ");
        Put("] >>\nendobj\n");
    }
    public void Append(byte[] png,int width,int height){
        if(png[24]!=8||png[25]!=2||png[28]!=0)throw new IOException("Format PNG incompatible avec le rapport.");
        int n=3+3*written++;
        Start();Put("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595.28 841.89] /Resources << /XObject << /Im "+(n+2)+" 0 R >> >> /Contents "+(n+1)+" 0 R >>\nendobj\n");
        string draw="q 595.28 0 0 841.89 0 0 cm /Im Do Q\n";
        Start();Put("<< /Length "+draw.Length+" >>\nstream\n"+draw+"endstream\nendobj\n");
        using(var bytes=new MemoryStream()){
            for(int p=8;p+12<=png.Length;){
                int len=(png[p]<<24)|(png[p+1]<<16)|(png[p+2]<<8)|png[p+3];
                if(Encoding.ASCII.GetString(png,p+4,4)=="IDAT")bytes.Write(png,p+8,len);
                p+=12+len;
            }
            Start();Put("<< /Type /XObject /Subtype /Image /Width "+width+" /Height "+height+" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /DecodeParms << /Predictor 15 /Colors 3 /Columns "+width+" /BitsPerComponent 8 >> /Length "+bytes.Length+" >>\nstream\n");
            bytes.WriteTo(file);Put("\nendstream\nendobj\n");
        }
    }
    public void Dispose(){
        using(file){
            long start=file.Position;
            Put("xref\n0 "+(offsets.Count+1)+"\n0000000000 65535 f \n");
            foreach(long off in offsets)Put(off.ToString("D10",CultureInfo.InvariantCulture)+" 00000 n \n");
            Put("trailer\n<< /Size "+(offsets.Count+1)+" /Root 1 0 R >>\nstartxref\n"+start+"\n%%EOF\n");
        }
    }
}
