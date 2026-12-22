using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pixel = System.Drawing.Point;

namespace PingYi;

// Keyframed walkthrough for the README. All pixels come from these drawing
// commands, the app icon and system fonts. Only the dwell tracker is live.
internal static class PointerDemo
{
    const int Width=960, Height=480, Fps=20, FrameCount=236;
    const double Press=4.65, Click=4.8, Hold=6.1, Release=8.4, Ready=8.85;
    const string Navy="#102536", Ink="#192F42", Teal="#007B71", Mint="#76F3D6", White="#FFFFFF";
    static readonly Point Left=new(152,243), Right=new(808,243), Start=new(501,251);
    static readonly Dictionary<string,Brush> Colors=new();
    static readonly Dictionary<string,Geometry> Paths=new();
    static readonly BitmapFrame Icon=new IconBitmapDecoder(
        new Uri(Path.Combine(AppContext.BaseDirectory,"app.ico")),BitmapCreateOptions.None,BitmapCacheOption.OnLoad)
        .Frames.OrderBy(f=>Math.Abs(f.PixelWidth-64)).First();
    static DrawingContext dc=null!;

    [STAThread]
    static void Main(string[] args)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        string dir=Directory.CreateDirectory(args[0]).FullName;
        var pointer=new PointerTracker(12,1500);
        double since=0, translated=double.PositiveInfinity;
        for (int i=0;i<FrameCount;i++)
        {
            double t=(double)i/Fps;
            Point mouse=Cursor(t);
            if (double.IsPositiveInfinity(translated))
            {
                var sample=pointer.Sample(new Pixel((int)mouse.X,(int)mouse.Y),i*1000/Fps);
                if (sample==PointerChange.Moved)
                {
                    if (t>1.1) throw new InvalidOperationException("Jitter restarted the dwell.");
                    since=t;
                }
                if (sample==PointerChange.Ready) translated=t+.25;
            }
            var anchor=new Point(pointer.Anchor.X,pointer.Anchor.Y);
            var scene=new DrawingVisual();
            TextOptions.SetTextRenderingMode(scene,TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(scene,BitmapScalingMode.HighQuality);
            using (dc=scene.RenderOpen())
            {
                double reset=Ease(t,11,11.5);
                bool left=t>=translated && t<Ready, right=t>=Ready;
                Header();
                Editor(t,mouse,left,right,reset);
                if (t<Ready) Frame(anchor,false);
                // The product's preview starts 230 ms after key down.
                if (t>=Hold+.23 && t<Release) Frame(mouse,true);
                if (t>=Release)
                {
                    dc.PushOpacity(1-reset);
                    Frame(Right,false);
                    dc.Pop();
                }
                if (reset>0)
                {
                    dc.PushOpacity(reset);
                    Frame(mouse,false);
                    dc.Pop();
                }
                Arrow(t,mouse);
                dc.PushOpacity(1-reset);
                Instructions(t,translated,Math.Clamp((t-since)/1.5,0,1));
                dc.Pop();
                if (reset>0)
                {
                    dc.PushOpacity(reset);
                    Instructions(0,translated,0);
                    dc.Pop();
                }
            }
            var bitmap=new RenderTargetBitmap(Width,Height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(scene);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(dir,$"frame-{i:000}.png"));
            png.Save(file);
        }
        if (!double.IsFinite(translated)) throw new InvalidOperationException("Dwell did not fire.");
    }

    static double Ease(double t,double from,double to)
    {
        double p=Math.Clamp((t-from)/(to-from),0,1);
        return p*p*(3-2*p);
    }

    static Point Cursor(double t)
    {
        Point Move(Point start,Point end,double from,double to,double arc=0)
        {
            double p=Ease(t,from,to);
            return start+(end-start)*p+new Vector(0,arc*Math.Sin(Math.PI*p));
        }
        Point lower=new(190,302), grid=new(119,211), away=new(206,249), export=new(885,330);
        if (t<1.1) return Move(Start,Left,.05,1.1,-10);
        if (t<3.3) return Left+new Vector(1.6*Math.Sin(t*13),1.4*Math.Cos(t*9));
        if (t<3.95) return Move(Left,lower,3.3,3.95,6);
        if (t<5.4) return Move(lower,grid,3.95,4.5,-9);
        if (t<Hold) return Move(grid,away,5.4,6,9);
        if (t<9.65) return Move(away,Right,6.4,7.95,-8);
        if (t<10.9) return Move(Right,export,9.65,10.4,-3);
        return Move(export,Start,10.9,11.75,-10);
    }

    static Brush Color(string hex)
    {
        if (Colors.TryGetValue(hex,out var color)) return color;
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return Colors[hex]=brush;
    }

    static Pen Pen(string color,double width)=>new(Color(color),width)
        {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
    static void Line(double x,double y,double x2,double y2,string hex,double width=1)=>
        dc.DrawLine(Pen(hex,width),new Point(x,y),new Point(x2,y2));
    static void Box(double x,double y,double w,double h,string hex,double radius=0,string? stroke=null)=>
        dc.DrawRoundedRectangle(Color(hex),stroke==null?null:Pen(stroke,1),new Rect(x,y,w,h),radius,radius);
    static void Dot(double x,double y,double r,string hex)=>dc.DrawEllipse(Color(hex),null,new Point(x,y),r,r);
    static void PathShape(string path,string? fill,string? stroke=null,double width=1.8)
    {
        if (!Paths.TryGetValue(path,out var shape))
        {
            shape=Geometry.Parse(path);
            shape.Freeze();
            Paths[path]=shape;
        }
        dc.DrawGeometry(fill==null?null:Color(fill),stroke==null?null:Pen(stroke,width),shape);
    }

    static FormattedText Glyphs(string text,double size,string color,bool bold=false)
    {
        var font=new FontFamily(text.Any(c=>c>=0x3000)?"Microsoft YaHei UI":"Segoe UI");
        var type=new Typeface(font,FontStyles.Normal,bold?FontWeights.SemiBold:FontWeights.Normal,FontStretches.Normal);
        return new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,type,size,Color(color),1);
    }

    static void Label(string text,double x,double y,double size,string color,bool bold=false,bool center=false)
    {
        var label=Glyphs(text,size,color,bold);
        dc.DrawText(label,new Point(Math.Round(x-(center?label.Width/2:0)),Math.Round(y-label.Height/2)));
    }

    static void Key(double x,double y,double width,string name,bool active=false)
    {
        Box(x,y-12,width,29,active?"#309A8C":"#476273",6);
        Box(x,y-15,width,29,active?Mint:"#213F51",6,active?Mint:"#5A7482");
        Label(name,x+width/2,y-1,16,active?Navy:White,true,true);
    }

    static void Header()
    {
        Box(0,0,Width,Height,Navy);
        dc.DrawImage(Icon,new Rect(26,16,36,36));
        Label("屏译",73,34,23,White,true);
        Line(141.5,24,141.5,44,"#425D6A");
        Label("鼠标圈模式",164,34,20,"#C7E7E5",true);
        Label("开关鼠标圈",672,34,16,"#ADCAD3");
        Key(772,34,48,"Ctrl");
        Label("+",832,33,17,"#ADCAD3",false,true);
        Key(844,34,40,"Alt");
        Label("+",896,33,17,"#ADCAD3",false,true);
        Key(908,34,28,"T");
    }

    static void Editor(double t,Point mouse,bool left,bool right,double reset)
    {
        Box(24,68,912,314,White,14);
        Box(24,68,912,46,"#F1F5F8",14);
        Box(24,90,912,24,"#F1F5F8");
        dc.PushTransform(new TranslateTransform(47,81));
        Box(0,0,20,20,"#225676",5);
        Dot(13,6,2,"#FFDE85");
        PathShape("M2,16 L8,7 L12,13 L15,9 L19,16Z","#83F2D3");
        dc.Pop();
        Label("Image Studio",77,90,16,Ink,true);
        Label("Sunrise.png",480,90,16,"#506773",false,true);
        PathShape("M814,91H826 M860,86H870V96H860Z M905,86L915,96 M905,96L915,86",null,"#566F7F",1.4);
        Box(280,114,400,268,"#E5ECF2");
        Line(24,114.5,936,114.5,"#D6E2E7");

        double grid=Ease(t,Click,Click+.2)*(1-reset);
        Picture(grid);
        void Text(string en,string cn,double x,double y,bool selected,bool title=false)
        {
            int size=title?21:19;
            if (selected)
            {
                double middle=x+Glyphs(en,size,Ink,title).Width/2;
                Label(cn,middle,y,size-1,Ink,title,true);
            }
            else Label(en,x,y,size,Ink,title);
        }
        Text("Canvas view","画布视图",52,155,left,true);
        Line(52,182.5,252,182.5,"#E1EBEC");
        Line(708,182.5,908,182.5,"#E1EBEC");
        for (int i=0;i<3;i++) Dot(896+6*i,156,1.9,"#78909C");
        PathShape("M231,151H250 M231,161H250",null,"#78909C");
        Dot(236,151,3.4,"#78909C");
        Dot(245,161,3.4,"#78909C");

        void Toggle(int row,string en,string cn,double position)
        {
            double y=row==0 ? 211 : row==1 ? 276 : 334;
            if (new Rect(44,y-23,216,46).Contains(mouse))
                Box(42,y-23,220,46,t>=Press && t<Click ? "#C5EDE3":"#EAF7F4",9);
            Text(en,cn,52,y,left);
            Box(213,y-11,39,22,"#ACBCC8",11);
            dc.PushOpacity(position);
            Box(213,y-11,39,22,Teal,11);
            dc.Pop();
            Dot(224+position*17,y,8,White);
        }
        Toggle(0,"Show grid","显示网格",grid);
        Toggle(1,"Show rulers","显示标尺",0);
        Toggle(2,"Snap to grid","吸附到网格",0);

        PathShape("M709,205H725V221 M713,201V217H729",null,"#516F80");
        PathShape("M724,282A8.5,8.5 0 1 1 726,274 M720,271L726,275 729,268",null,"#516F80");
        Box(708,312,200,44,new Rect(708,312,200,44).Contains(mouse)?"#00665F":Teal,9);
        PathShape("M738,334V342H756V334 M747,336V325 M742,330L747,325L752,330",null,White,2);
        void Actions(bool translated)
        {
            Text("Quick actions","快捷操作",708,155,translated,true);
            Text("Crop image","裁剪图片",742,211,translated);
            Text("Rotate right","向右旋转",742,276,translated);
            Label(translated?"导出图片":"Export image",822,333,18,White,true,true);
        }
        dc.PushOpacity(1-reset);
        Actions(right);
        dc.Pop();
        if (reset>0)
        {
            dc.PushOpacity(reset);
            Actions(false);
            dc.Pop();
        }
    }

    // Original vector art for the editor's canvas. The grid is a response
    // from the mock editor, independent of which labels are translated.
    static void Picture(double grid)
    {
        dc.PushTransform(new TranslateTransform(312,143));
        for (int i=1;i<=8;i++) Box(-i,3-i,336+2*i,210+2*i,"#07122C40",5+i);
        dc.PushClip(new RectangleGeometry(new Rect(0,0,336,210),5,5));
        var sky=new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#8FD7DD"),
            (Color)ColorConverter.ConvertFromString("#FFE29C"),90);
        sky.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFA68A"),.67));
        dc.DrawRectangle(sky,null,new Rect(0,0,336,122));
        Dot(194,65,31,"#FFF4BD");
        PathShape("M0,51L54,51 62,56 131,56 120,51 97,50 77,44 68,45 50,36 0,38Z","#77FFF0D6");
        PathShape("M336,21L311,21 284,35 249,35 236,39 336,39Z","#85FFF0D6");
        PathShape("M0,100L51,60 106,99 148,73 157,76 175,67 204,92 258,57 311,95 336,81 V148 H0Z","#C18083");
        PathShape("M0,46L21,55 43,74 84,37 99,56 113,66 138,95 148,93 187,116 H0Z","#537B94");
        PathShape("M49,69L84,37 99,56 113,66 93,58 88,61 79,53 72,65 67,60Z","#FFF2D1");
        PathShape("M0,82Q38,75 84,98L107,92 184,120 H0Z","#236076");
        PathShape("M177,118L229,88 245,86 271,63 291,73 336,40 V118Z","#41748A");
        PathShape("M222,115L263,92 275,93 336,63 V125Z","#0F5568");
        Box(0,116,336,94,"#35A3AD");
        PathShape("M0,116H336L267,135 222,140 192,136 164,139 124,137 0,161Z","#62BDB3");
        PathShape("M191,116H210L220,127 191,131 215,134 185,136 179,127 195,122 166,120Z","#FFD395");
        PathShape("M0,68L22,73 44,97 67,101 90,116 124,120 137,124 0,132Z","#174D61");
        PathShape("M336,96L310,99 291,108 245,115 231,121 258,124 336,125Z","#174D61");
        PathShape("M135,144H157 M165,151H200 M61,134H79 M190,141H206 M227,154H260 M153,126H170 M207,127H233",null,"#A1F2D8",1.6);
        PathShape("M137,158H151L146,164H141Z","#253F57");
        PathShape("M144,155V134L130,155Z","#FFF6DB");
        PathShape("M146,155V138L156,155Z","#FFD597");
        PathShape("M118,27q6,-2 10,4q2,-6 9,-6 M146,42q4,-2 7,2q2,-5 7,-5",null,"#344F61",1.8);
        PathShape("M0,152 Q43,163 94,192 L176,210 H0Z","#176474");
        PathShape("M336,136Q291,139 255,174L224,175 152,210H336Z","#165164");
        void Pine(double x,double y,double h)
        {
            dc.PushTransform(new TranslateTransform(x,y));
            dc.PushTransform(new ScaleTransform(h/100,h/100));
            PathShape("M0,-100L-11,-67 -6,-69 -17,-46 -10,-48 -23,-20 -3,-24 -3,0 3,0 3,-24 23,-20 10,-48 17,-46 6,-69 11,-67Z","#113951");
            dc.Pop(); dc.Pop();
        }
        Pine(5,204,114); Pine(38,201,86); Pine(63,208,54); Pine(84,204,42);
        Pine(236,194,39); Pine(256,190,61); Pine(283,185,50); Pine(315,190,109); Pine(334,192,86);
        PathShape("M0,174Q45,174 123,205 L145,210 H0Z M336,156Q296,165 275,173L210,192 168,210H336Z","#113951");
        if (grid>0)
        {
            dc.PushOpacity(grid);
            for (int i=1;i<8;i++) Line(i*42+.5,0,i*42+.5,210,"#B0FFFFFF",1.15);
            for (int i=1;i<5;i++) Line(0,i*42+.5,336,i*42+.5,"#B0FFFFFF",1.15);
            dc.Pop();
        }
        dc.Pop(); dc.Pop();
    }

    // Match TranslationWindow.PaintFrame. Only long-press aiming has a dashed
    // outline. The old translated area stays marked until the result is ready.
    static void Frame(Point center,bool aiming)
    {
        const double width=236,height=244;
        var bounds=new Rect(Math.Round(center.X-width/2),Math.Round(center.Y-height/2),width,height);
        const string shadow="#DB0C3540", corner="#71F6DA";
        if (aiming)
        {
            dc.DrawRectangle(Color("#0F28FAC4"),Pen(shadow,3),bounds);
            var dash=Pen(corner,1.5);
            dash.DashStyle=DashStyles.Dash;
            dc.DrawRectangle(null,dash,bounds);
        }
        foreach (var color in new[]{shadow,corner})
        foreach (int sx in new[]{-1,1})
        foreach (int sy in new[]{-1,1})
        {
            double x=sx==1?bounds.Left:bounds.Right, y=sy==1?bounds.Top:bounds.Bottom;
            double w=color==shadow?4:2;
            Line(x,y,x+sx*17,y,color,w);
            Line(x,y,x,y+sy*17,color,w);
        }
    }

    static void Arrow(double t,Point mouse)
    {
        dc.PushTransform(new TranslateTransform(Math.Round(mouse.X),Math.Round(mouse.Y)));
        double size=t>=Press && t<Click ? .79 : .9;
        if (t>=Press && t<Click+.39)
        {
            double p=Ease(t,Press,Click+.39);
            dc.PushOpacity(1-p);
            double r=9+p*32;
            dc.DrawEllipse(Color("#5101E5B8"),Pen(Teal,3),new Point(0,0),r,r);
            dc.Pop();
        }
        dc.PushTransform(new ScaleTransform(size,size));
        const string cursor="M0,0L0,24 6.5,17.8 11.5,28 16,25.7 11.2,15.8 20,15.8Z";
        dc.PushTransform(new TranslateTransform(0,1.4));
        PathShape(cursor,"#480B2530","#480B2530",3);
        dc.Pop();
        PathShape(cursor,"#102638",White,2.2);
        dc.Pop(); dc.Pop();
    }

    static void Instructions(double t,double translated,double progress)
    {
        int stage=t<translated?0:t<4.1?1:t<Hold?2:t<Release?3:4;
        string text=stage switch {
            0=>"停稳 1.5 秒，自动翻译框内文字",
            1=>"在框内移动，译文保持原位",
            2=>"点击「显示网格」，原按钮照常响应",
            3=>"按住",
            _=>"松开"
        };
        const int size=23;
        double y=425;
        if (stage<3)
        {
            double x=(Width-Glyphs(text,size,White,true).Width-52)/2;
            Label(text,x+52,y,size,White,true);
            dc.PushTransform(new TranslateTransform(x+16,y+1));
            if (stage==0)
            {
                dc.DrawEllipse(null,Pen("#395867",3),new Point(),15,15);
                for (int i=1;i<=progress*60;i++)
                {
                    double a=(i-1)*Math.PI/30, b=i*Math.PI/30;
                    Line(15*Math.Sin(a),-15*Math.Cos(a),15*Math.Sin(b),-15*Math.Cos(b),Mint,3);
                }
                PathShape("M0,-8V0L6,3",null,Mint,2);
            }
            else if (stage==1)
                PathShape("M-16,0H16 M0,-16V16 M-11,5L-16,0 -11,-5 M11,5L16,0 11,-5 M-5,-11L0,-16 5,-11 M-5,11L0,16 5,11",null,Mint,2);
            else
                PathShape("M-5,-6L-4,13 1,9 6,16 10,13 6,6 13,5Z M-5,-11V-16 M-15,-6H-10 M-13,-14L-10,-11 M-13,1L-10,-2 M0,-11L3,-14",null,Mint,2);
            dc.Pop();
        }
        else
        {
            string more=stage==3?"移动鼠标，预览新位置":"新译文出现后再替换旧译文";
            double x=(Width-Glyphs(more,size,White,true).Width-118)/2;
            Label(text,x,y,size,White,true);
            Key(x+57,y+1,48,"F8",stage==3);
            Label(more,x+118,y,size,White,true);
        }
        for(int i=0;i<5;i++) Box(367+i*46,460,41,4,i==stage?Mint:"#3B5361",2);
    }
}
