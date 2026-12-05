$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assetRoot = Join-Path (Split-Path $PSScriptRoot -Parent) 'assets'
[void][IO.Directory]::CreateDirectory($assetRoot)

# Geometry is shared by the SVG source and the Windows raster exports below.
$svg = @'
<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <defs>
    <linearGradient id="tile" x2="0" y2="1"><stop stop-color="#263649"/><stop offset="1" stop-color="#152230"/></linearGradient>
    <linearGradient id="back" x2="0" y2="1"><stop stop-color="#556b84"/><stop offset="1" stop-color="#344b63"/></linearGradient>
    <linearGradient id="front" x2="0" y2="1"><stop stop-color="#9bf1d7"/><stop offset="1" stop-color="#42bf9a"/></linearGradient>
  </defs>
  <rect x="8" y="8" width="240" height="240" rx="56" fill="url(#tile)"/>
  <rect x="8.75" y="8.75" width="238.5" height="238.5" rx="55.25" fill="none" stroke="#3a4d62" stroke-width="1.5"/>
  <rect x="78" y="45" width="132" height="146" rx="23" fill="url(#back)" stroke="#6b839b" stroke-width="2"/>
  <path d="M103 66H179" stroke="#a5b9cc" stroke-width="5" stroke-linecap="round" opacity=".65"/>
  <rect x="42" y="89" width="156" height="128" rx="25" fill="#071a20" opacity=".24"/>
  <rect x="42" y="79" width="156" height="128" rx="25" fill="url(#front)" stroke="#bbffe7" stroke-width="2"/>
  <g fill="none" stroke="#153e39" stroke-width="12" stroke-linecap="round" stroke-linejoin="round">
    <path d="M78 122H162M146 106L162 122L146 138"/>
    <path d="M162 164H78M94 148L78 164L94 180"/>
  </g>
</svg>
'@
[IO.File]::WriteAllText((Join-Path $assetRoot 'codex-profiles.svg'), $svg + [Environment]::NewLine, (New-Object Text.UTF8Encoding($false)))

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class CodexProfilesIconArtwork
{
    private static GraphicsPath Rounded(float x, float y, float w, float h, float radius)
    {
        GraphicsPath path = new GraphicsPath(); float d = radius * 2;
        path.AddArc(x, y, d, d, 180, 90); path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90); path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure(); return path;
    }
    private static void Card(Graphics g, float x, float y, float w, float h, float radius, string top, string bottom, string border, float stroke)
    {
        using (GraphicsPath path = Rounded(x,y,w,h,radius))
        using (LinearGradientBrush fill = new LinearGradientBrush(new PointF(x,y),new PointF(x,y+h),ColorTranslator.FromHtml(top),ColorTranslator.FromHtml(bottom)))
        {
            g.FillPath(fill,path);
            if (border != null) using (Pen pen = new Pen(ColorTranslator.FromHtml(border),stroke)) g.DrawPath(pen,path);
        }
    }
    private static void Line(Graphics g, Pen pen, params PointF[] points) { g.DrawLines(pen,points); }
    private static Bitmap Draw()
    {
        Bitmap image = new Bitmap(1024,1024,PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(image))
        {
            g.Clear(Color.Transparent); g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.ScaleTransform(4,4);
            Card(g,8,8,240,240,56,"#263649","#152230","#3a4d62",1.5f);
            Card(g,78,45,132,146,23,"#556b84","#344b63","#6b839b",2);
            using(Pen pen = new Pen(Color.FromArgb(166,165,185,204),5))
            { pen.StartCap=pen.EndCap=LineCap.Round; g.DrawLine(pen,103,66,179,66); }
            using(GraphicsPath shadow=Rounded(42,89,156,128,25))
            using(SolidBrush brush=new SolidBrush(Color.FromArgb(61,7,26,32))) g.FillPath(brush,shadow);
            Card(g,42,79,156,128,25,"#9bf1d7","#42bf9a","#bbffe7",2);
            using(Pen pen=new Pen(ColorTranslator.FromHtml("#153e39"),12))
            {
                pen.StartCap=pen.EndCap=LineCap.Round; pen.LineJoin=LineJoin.Round;
                Line(g,pen,new PointF(78,122),new PointF(162,122));
                Line(g,pen,new PointF(146,106),new PointF(162,122),new PointF(146,138));
                Line(g,pen,new PointF(162,164),new PointF(78,164));
                Line(g,pen,new PointF(94,148),new PointF(78,164),new PointF(94,180));
            }
        }
        return image;
    }
    public static void Export(string directory)
    {
        using(Bitmap source=Draw())
        {
            source.Save(Path.Combine(directory,"codex-profiles.png"),ImageFormat.Png);
            int[] sizes={16,20,24,32,40,48,64,128,256}; byte[][] images=new byte[sizes.Length][];
            for(int i=0;i<sizes.Length;i++)
            {
                using(Bitmap bitmap=new Bitmap(sizes[i],sizes[i],PixelFormat.Format32bppArgb))
                using(Graphics g=Graphics.FromImage(bitmap))
                using(MemoryStream buffer=new MemoryStream())
                {
                    g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                    g.DrawImage(source,new Rectangle(0,0,sizes[i],sizes[i]));
                    bitmap.Save(buffer,ImageFormat.Png); images[i]=buffer.ToArray();
                }
            }
            using(BinaryWriter writer=new BinaryWriter(File.Create(Path.Combine(directory,"codex-profiles.ico"))))
            {
                writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)sizes.Length);
                int offset=6+16*sizes.Length;
                for(int i=0;i<sizes.Length;i++)
                {
                    writer.Write((byte)(sizes[i]==256?0:sizes[i]));writer.Write((byte)(sizes[i]==256?0:sizes[i]));
                    writer.Write((byte)0);writer.Write((byte)0);writer.Write((ushort)1);writer.Write((ushort)32);
                    writer.Write(images[i].Length);writer.Write(offset);offset+=images[i].Length;
                }
                foreach(byte[] bytes in images)writer.Write(bytes);
            }
        }
    }
}
'@
[CodexProfilesIconArtwork]::Export($assetRoot)
Write-Output (Join-Path $assetRoot 'codex-profiles.ico')
