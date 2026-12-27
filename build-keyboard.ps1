[CmdletBinding()]
param([switch]$Test,[string]$Output="邻屏.exe")
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$compiler=Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$obj=Join-Path $PSScriptRoot 'obj'
[void][IO.Directory]::CreateDirectory($obj)
$common=@('/nologo','/langversion:5','/warnaserror','/optimize+','/codepage:65001','/platform:anycpu','/r:System.Security.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:Microsoft.CSharp.dll')
function Build-LocalCheck([string]$name,[string[]]$paths) {
    $dest=Join-Path $obj ($name+'.exe')
    $source = @("tests\$name.cs") + $paths
    & $compiler @common /target:exe "/out:$dest" $source
    if ($LASTEXITCODE -ne 0) {throw "Compile failed $name"}
    if($name -eq 'Personalize'){ & $dest (Join-Path $obj 'public-id.txt') }
    else{ & $dest }
    if ($LASTEXITCODE -ne 0) {throw "Test failed $name"}
}
Push-Location -LiteralPath $PSScriptRoot
try {
if ($Test) {
    Build-LocalCheck 'HandOffChecks' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\Handoff.cs')
    Build-LocalCheck 'PairChecks' @('keyboard\Device.cs','keyboard\Lang.cs')
    Build-LocalCheck 'PackageChecks' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\PackageCleanup.cs','keyboard\Upgrade.cs')
    Build-LocalCheck 'InputChecks' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\Session.cs')
    Build-LocalCheck 'LatencyChecks' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\Session.cs')
    Build-LocalCheck 'StreamChecks' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\Session.cs')
    Build-LocalCheck 'PatchLoopChecks' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\Session.cs','keyboard\FrameDelta.cs','keyboard\FramePacer.cs','keyboard\ShareSource.cs','keyboard\LiveImage.cs')
    Build-LocalCheck 'GlowChecks' @('keyboard\Glow.cs')
    Build-LocalCheck 'WaveChecks' @('keyboard\Glow.cs','keyboard\BorderWave.cs')
    Build-LocalCheck 'CaptureChecks' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\MousePad.cs','keyboard\Portal.cs','keyboard\BorderWave.cs','keyboard\Glow.cs','src\Positions.cs')
    Build-LocalCheck 'WindowFixtureChecks' @('keyboard\ShareSource.cs')
    Build-LocalCheck 'LiveImageChecks' @('keyboard\LiveImage.cs','keyboard\ShareSource.cs')
    Build-LocalCheck 'ViewerChecks' @('keyboard\Viewer.cs','keyboard\Session.cs','keyboard\Device.cs','keyboard\Lang.cs')
    Build-LocalCheck 'Geometry' @('src\Positions.cs')
    Build-LocalCheck 'GameChecks' @('keyboard\GameGuard.cs')
    Build-LocalCheck 'MarkerChecks' @('keyboard\PointerMarker.cs')
    $traySources=@(Get-ChildItem -Path 'keyboard' -Filter '*.cs' | Where-Object { $_.Name -ne 'LocalNet.cs' -and $_.Name -ne 'DesktopInput.cs' } | Select-Object -ExpandProperty FullName)
    $trayArgs=@('/target:exe','/main:TrayChecks','/out:obj\TrayChecks.exe','src\Positions.cs','tests\TrayChecks.cs')
    & $compiler @common @trayArgs @traySources
    if ($LASTEXITCODE -ne 0) {throw 'TrayChecks compile error'}
    & .\obj\TrayChecks.exe 'obj\trayTest' 'obj\test-id.txt'
    if ($LASTEXITCODE -ne 0) {throw 'TrayChecks identity error'}
    & $compiler @common @trayArgs @traySources '/resource:obj\test-id.txt,TwinDesk.Anchor'
    if ($LASTEXITCODE -ne 0) {throw 'TrayChecks resource error'}
    & .\obj\TrayChecks.exe 'obj\trayTest'
    if ($LASTEXITCODE -ne 0) {throw 'TrayChecks UI error'}
    foreach($mode in 'normal','--web-busy','--web-retry'){
        $dir=Join-Path $obj ('JoinLoopback-'+[guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($dir)
        & $compiler @common /define:RECONNECT_SEED "/out:$dir\Seed.exe" keyboard\Device.cs keyboard\Lang.cs tests\ReconnectChecks.cs
        if ($LASTEXITCODE -ne 0) {throw 'Reconnect seed compile failed'}
        & "$dir\Seed.exe"
        if ($LASTEXITCODE -ne 0) {throw 'Reconnect identity failed'}
        & $compiler @common "/resource:$dir\Anchor.txt,TwinDesk.Anchor" "/out:$dir\Reconnect.exe" keyboard\Device.cs keyboard\Lang.cs tests\ReconnectChecks.cs keyboard\Join.cs keyboard\Session.cs
        if ($LASTEXITCODE -ne 0) {throw 'Reconnect test compile failed'}
        & "$dir\Reconnect.exe" $mode
        if ($LASTEXITCODE -ne 0) {throw "Reconnect failed $mode"}
    }
}
Build-LocalCheck 'Personalize' @('keyboard\Device.cs','keyboard\Lang.cs','keyboard\LocalNet.cs')
Add-Type -AssemblyName System.Drawing
function New-TwinDeskArtwork([int]$Pixels = 256) {
    if (-not ('TwinRibbonIcon' -as [type])) {
        Add-Type -TypeDefinition @'
public static class TwinRibbonIcon
{
    const double Pi=System.Math.PI;
    static double Clamp(double x){return x<0?0:x>1?1:x;}
    static double Smooth(double x){x=Clamp(x);return x*x*(3-2*x);}
    static double Sq(double t){return t*t;}
    static double Glow(double x,double y,double rx,double ry){return System.Math.Exp(-Sq(x/rx)-Sq(y/ry));}
    static double Cubic(double a,double b,double c,double d,double t){
        double s=1-t;return a*s*s*s+3*b*s*s*t+3*c*s*t*t+d*t*t*t;
    }
    static void Path(double phase,out double x,out double y) {
        // Tangent-matched cubic shoulders and a generous counter in each loop.
        double t=phase-8*System.Math.Floor(phase/8);
        double a=t%4; if(a>2)a=4-a;
        double xx=a<1?Cubic(0,17,24,45,a):Cubic(45,68,85,85,a-1);
        double yy=a<1?Cubic(0,-18,-40,-40,a):Cubic(-40,-40,-23,0,a-1);
        if(t>=4)xx=-xx;
        if((t%4)>2)yy=-yy;
        double angle=-.52;
        x=xx*System.Math.Cos(angle)-yy*System.Math.Sin(angle);
        y=xx*System.Math.Sin(angle)+yy*System.Math.Cos(angle);
    }

    static byte Channel(double x){return (byte)(x<0?0:x>255?255:x+.5);}
    // Three separable box passes form a smooth penumbra, with separate
    // occlusion masks for the whole mark and the raised crossover.
    static float[] Shadow(float[] depth,int n,float threshold,int radius){
        float[] a=new float[n*n],b=new float[n*n];
        for(int i=0;i<a.Length;i++)a[i]=depth[i]>threshold?1:0;
        for(int pass=0;pass<3;pass++){
            for(int axis=0;axis<2;axis++){
                for(int row=0;row<n;row++){
                    int stride=axis==0?1:n;
                    int start=axis==0?row*n:row;
                    float sum=0;
                    for(int j=-radius;j<n;j++){
                        if(j+radius<n)sum+=a[start+(j+radius)*stride];
                        if(j-radius-1>=0)sum-=a[start+(j-radius-1)*stride];
                        if(j>=0)b[start+j*stride]=sum/(radius*2+1);
                    }
                }
                var temp=b;b=a;a=temp;
            }
        }
        return a;
    }
    public static byte[] Render(int pixels) {
        bool tiny=pixels<=24;
        int n=tiny?256:768;
        double scale=n/256.0;
        byte[] rgba=new byte[4*n*n];
        float[] depth=new float[n*n];
        for(int i=0;i<depth.Length;i++)depth[i]=-80;
        // Sweep a rounded, subtly twisting surface along the loop. A depth
        // buffer lets the upper fold cover the lower one at the crossing.
        for(int k=0;k<4096;k++){
            double t=k/512.0, theta=t*Pi/4;
            double x,y,xx,yy;
            Path(t,out x,out y);Path(t+.0005,out xx,out yy);
            double len=System.Math.Sqrt(Sq(xx-x)+Sq(yy-y));
            double tx=(xx-x)/len,ty=(yy-y)/len,nx=-ty,ny=tx;
            double cos=System.Math.Cos(theta),sin=System.Math.Sin(theta);
            if(tiny){x*=1.05;y*=1.05;}
            double width=tiny?(pixels==16?18.4:19.0):(16+5.2*Sq(cos)-2.1*Sq(System.Math.Sin(theta*2+.45))+1.9*System.Math.Sin(theta*2-.5));
            double tilt=10*System.Math.Sin(2*theta-.85);
            double upper=Smooth((cos+.5)*1.15);
            double ice=Smooth((y+90)/170);
            double r0=11+upper*(240-40*ice);
            double g0=168-84*ice+upper*(86+51*ice);
            double b0=255;
            double h=19*cos;
            for(double edge=-width;edge<=width;edge+=.18){
                double u=edge/width;
                double bell=System.Math.Sqrt(System.Math.Max(.0001,1-Sq(u)));
                double z=h+8*bell+u*tilt;
                int col=(int)((128+x+edge*nx)*scale);
                int row=(int)((128+y+edge*ny)*scale);
                int idx=row*n+col;
                if(z<depth[idx])continue;
                double slope=(tilt-8*u/bell)/width;
                double light=(.89*ny+.44*nx)*slope;
                double soft=Clamp((.72+light*.75)/System.Math.Sqrt(1+slope*slope));
                double white=Clamp(Glow(u+.64,0,.25,1)*.22+.8*Sq(1-bell)+Sq(Sq(u))*.06);
                // A grazing key light traces the outer bevel and cools the pearl face.
                double chord=System.Math.Exp(-Sq((u-.55*System.Math.Cos(2*theta+.3))/.34));
                if(!tiny)white=Clamp(white+.25*chord*upper+.175*Glow(u-.92,0,.055,1));
                double factor=.402+.64*soft;
                if(tiny){factor=.95+.10*soft;white*=.6;}
                double cyan=System.Math.Exp(-Sq((u+.46)/.85))*(System.Math.Exp(-Sq((t-3.42)/1.2))+.7*System.Math.Exp(-Sq((t-5.35)/.75)));
                double r=r0*factor+cyan*37;
                double g=(g0+cyan*118)*factor+upper*5;
                double b=tiny?255:b0*(.77+.29*soft);
                int p=4*idx;
                rgba[p]=Channel(b+(255-b)*white);
                rgba[p+1]=Channel(g+(255-g)*white);
                rgba[p+2]=Channel(r+(255-r)*white);
                rgba[p+3]=255;
                depth[idx]=(float)z;
            }
        }
        float[] cast=tiny?null:Shadow(depth,n,-70,30);
        float[] crossing=tiny?null:Shadow(depth,n,5,24);
        for(int row=0;row<n;row++)
        for(int col=0;col<n;col++){
            int i=row*n+col,p=4*i;
            double x=(col+.5)/scale-128,y=(row+.5)/scale-128;
            double z=depth[i];
            double occlusion=0;
            if(!tiny&&row>21&&col>9){
                int sample=i-n*21-9;
                if(z<-70)occlusion=cast[sample];
                else if(z<0)occlusion=crossing[sample]*Smooth(-z/6);
            }
            if(z>-80){
                double shadow=1-.57*occlusion;
                rgba[p]=Channel(rgba[p]*shadow);
                rgba[p+1]=Channel(rgba[p+1]*shadow);
                rgba[p+2]=Channel(rgba[p+2]*shadow);
                continue;
            }
            double power=4.7;
            double d=127.2-System.Math.Pow(System.Math.Pow(System.Math.Abs(x),power)+System.Math.Pow(System.Math.Abs(y),power),1/power);
            if(d<-.5)continue;
            double shine=Glow(x+87,y+118,132,110);
            double purple=Glow(x-100,y-111,131,97);
            double halo=Glow(x-47,y+54,70,62)+Glow(x+67,y-14,62,65);
            double r=7+29*shine+44*purple+2*halo;
            double g=14+58*shine+16*purple+25*halo;
            double b=39+89*shine+95*purple+59*halo;
            double edgeGlow=1.1*Glow(d-.9,0,.65,1)+.15*Glow(d-1,0,5,1);
            double rim=edgeGlow*(.24+.62*shine+.18*purple);
            double ambient=1-.78*occlusion;
            rgba[p]=Channel(b*ambient+rim*170);
            rgba[p+1]=Channel(g*ambient+rim*175);
            rgba[p+2]=Channel(r*ambient+rim*155);
            rgba[p+3]=Channel(Clamp(d+.5)*255);
        }
        return rgba;
    }
}
'@
    }
    $pixelsBGRA = [TwinRibbonIcon]::Render($Pixels)
    $n = [int][Math]::Sqrt($pixelsBGRA.Length / 4)
    $bitmap = [Drawing.Bitmap]::new($n,$n)
    $data = $bitmap.LockBits([Drawing.Rectangle]::new(0,0,$n,$n), [Drawing.Imaging.ImageLockMode]::WriteOnly,
        [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try { [Runtime.InteropServices.Marshal]::Copy($pixelsBGRA,0,$data.Scan0,$pixelsBGRA.Length) }
    finally { $bitmap.UnlockBits($data) }
    return $bitmap
}

function Write-TwinDeskIcon([string] $Path) {
    # Traditional 32-bit DIB frames for taskbar sizes, lossless PNG for Explorer.
    $sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
    $art = New-TwinDeskArtwork
    $large = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($Path))
    try {
        $preview = [Drawing.Bitmap]::new(256, 256)
        try {
            $renderer = [Drawing.Graphics]::FromImage($preview)
            try {
                $renderer.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $renderer.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::Half
                $renderer.DrawImage($art, [Drawing.Rectangle]::new(0,0,256,256))
            } finally { $renderer.Dispose() }
            $preview.Save($large, [Drawing.Imaging.ImageFormat]::Png)
        } finally { $preview.Dispose() }
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        foreach ($s in $sizes) {
            $length = if ($s -eq 256) { $large.Length } else { 40 + 4 * $s * $s + 4 * (($s + 31) -shr 5) * $s }
            $sizeByte = $s -band 255
            $writer.Write([byte[]]@($sizeByte, $sizeByte, 0, 0))
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$length)
            $writer.Write([uint32]$offset)
            $offset += $length
        }
        foreach ($s in $sizes) {
            if ($s -eq 256) { $writer.Write($large.ToArray()); continue }
            $bitmap = [Drawing.Bitmap]::new($s, $s)
            $bounds = [Drawing.Rectangle]::new(0, 0, $s, $s)
            try {
                $g = [Drawing.Graphics]::FromImage($bitmap)
                try {
                    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::Half
                    if ($s -le 24) {
                        $tiny = New-TwinDeskArtwork $s
                        try { $g.DrawImage($tiny, $bounds) } finally { $tiny.Dispose() }
                    } else { $g.DrawImage($art, $bounds) }
                } finally { $g.Dispose() }
                $writer.Write([int]40)
                $writer.Write([int]$s)
                $writer.Write([int]($s * 2))
                $writer.Write([uint16]1)
                $writer.Write([uint16]32)
                $writer.Write([byte[]]::new(24))
                $data = $bitmap.LockBits($bounds, [Drawing.Imaging.ImageLockMode]::ReadOnly,
                    [Drawing.Imaging.PixelFormat]::Format32bppArgb)
                try {
                    $row = [byte[]]::new(4 * $s)
                    $maskStride = 4 * (($s + 31) -shr 5)
                    $mask = [byte[]]::new($maskStride * $s)
                    for ($y = 0; $y -lt $s; ++$y) {
                        $ptr = [IntPtr]::Add($data.Scan0, ($s - 1 - $y) * $data.Stride)
                        [Runtime.InteropServices.Marshal]::Copy($ptr, $row, 0, $row.Length)
                        $writer.Write($row)
                        for ($x = 0; $x -lt $s; ++$x) {
                            if ($row[4 * $x + 3] -eq 0) {
                                $idx = $maskStride * $y + ($x -shr 3)
                                $mask[$idx] = $mask[$idx] -bor (128 -shr ($x % 8))
                            }
                        }
                    }
                    $writer.Write($mask)
                } finally { $bitmap.UnlockBits($data) }
            } finally { $bitmap.Dispose() }
        }
    } finally {
        $writer.Dispose()
        $large.Dispose()
        $art.Dispose()
    }
}

$icon = Join-Path $obj 'TwinDesk.ico'
Write-TwinDeskIcon $icon
$manifest = Join-Path $PSScriptRoot 'src\app.manifest'
$public = Join-Path $obj 'public-id.txt'
$sources = @(Get-ChildItem -LiteralPath 'keyboard' -File -Filter '*.cs' | Sort-Object Name | Select-Object -ExpandProperty FullName)
if ($Test) {
    & $compiler @common /target:exe /main:PanelChecks "/win32manifest:$manifest" "/win32icon:$icon" "/out:$obj\PanelChecks.exe" src\Positions.cs tests\PanelChecks.cs @sources
    if ($LASTEXITCODE -ne 0) {throw 'Panel checks compile failed'}
    & "$obj\PanelChecks.exe"
    if ($LASTEXITCODE -ne 0) {throw 'Panel checks failed'}
    & $compiler @common /target:exe /main:MotionChecks "/win32manifest:$manifest" "/out:$obj\MotionChecks.exe" src\Positions.cs tests\MotionChecks.cs @sources
    if ($LASTEXITCODE -ne 0) {throw 'Motion checks compile failed'}
    & "$obj\MotionChecks.exe"
    if ($LASTEXITCODE -ne 0) {throw 'Motion checks failed'}
}
$destination=[IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot,$Output))
if([IO.Path]::GetExtension($destination) -ne '.exe'){throw 'Please use an .exe destination'}
& $compiler @common /target:winexe /main:TwinDesk.Program "/win32manifest:$manifest" "/win32icon:$icon" "/resource:$public,TwinDesk.Anchor" "/out:$destination" src\Positions.cs @sources
if ($LASTEXITCODE -ne 0) {throw 'Keyboard app compile failed'}
Write-Output "Built $destination"
} finally {Pop-Location}
