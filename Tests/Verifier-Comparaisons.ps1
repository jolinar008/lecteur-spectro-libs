$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$app=[Reflection.Assembly]::LoadFile((Resolve-Path .\LecteurSpectro-Identification-ILM-Materiaux.exe).Path)
$dir=Get-ChildItem .\Tests -Directory -Filter 'Resultats-cache-*' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$path=(Join-Path $dir.FullName 'Cas\donnees\voie0\spectro.dat')
$it=$app.GetType('CalibratedInput')
$c=[Activator]::CreateInstance($it,$true)
$c.Name='Essai';$c.Path=$path;$c.Wavelengths=[double[]](0..2047 | ForEach-Object {300+$_*0.1})
$ins=[Array]::CreateInstance($it,1);$ins[0]=$c
$t=$app.GetType('QuickDialog')
$ui=$t.GetConstructors()[0].Invoke(@($ins,23,21,$false))
$flag=[Reflection.BindingFlags]'NonPublic,Instance'
$box=$t.GetField('referenceBox',$flag).GetValue($ui)
if($box.Items.Count -ne 1){throw 'Preset'}
$add=$t.GetMethod('Add',$flag)
$names=[string[]]@('Cu','Al','Si')
$px=200,300,800
$ft=$app.GetType('Evidence+Finding')
$arr=[Array]::CreateInstance($ft,3)
foreach($i in 0..2){
 if(!$add.Invoke($ui,@($names[$i],[double]$c.Wavelengths[$px[$i]]))){throw 'ajout'}
 $f=[Activator]::CreateInstance($ft,$true)
 $f.Input=$c;$f.Pixel=$px[$i];$arr[$i]=$f
}
$overview=$t.GetMethod('Overview',$flag)
$overview.Invoke($ui,$null)
$box.SelectedIndex=2
if($box.Items.Count -ne 4 -or $box.Text -notmatch 'Al'){throw 'référence'}
$lines=$t.GetField('lines',$flag).GetValue($ui)
$lines.SetItemChecked(1,$false)
$overview.Invoke($ui,$null)
if($box.SelectedIndex -ne 0){throw 'référence obsolète'}
$ui.Dispose()
$method=$t.GetMethod('CompareChannels',[Reflection.BindingFlags]'Static,NonPublic')
foreach($case in @(@(23,21,1,$false),@(23,21,3,$true),@(17,28,2,$false))){
 $w,$h,$bin,$zig=$case
 foreach($k in 1,2){
 $worker=[Activator]::CreateInstance($app.GetType('QuickEngine'),$true)
 $worker.DiskEnabled=$false
 $params=@($worker,$arr,$names,$w,$h,$zig,[int[]](1..$k),[int[]](@(1000,1)[0..($k-1)]),$bin,$null)
 $images=$method.Invoke($null,$params)
 if($images.Length -ne (3-$k) -or $images[0].Height -ne [Math]::Ceiling($h/$bin)){throw 'dimensions'}
 if($images[0].GetPixel(0,0).ToArgb() -ne [Drawing.Color]::FromArgb(220,224,230).ToArgb() -or $images[0].GetPixel(0,([int][Math]::Floor(16/$bin))).ToArgb() -eq [Drawing.Color]::FromArgb(220,224,230).ToArgb()){throw 'masque'}
 "$w x $h | bloc $bin | $k ref | $($params[9][0])"
 foreach($img in $images){$img.Dispose()}
 }
}
if((Get-FileHash -InputStream $app.GetManifestResourceStream('LecteurSpectro.LogoILM.png')).Hash -ne (Get-FileHash Assets\logo-ilm.png).Hash){throw 'logo'}
$app.GetName().Version.ToString()