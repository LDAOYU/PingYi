using System.Diagnostics;
using System.Runtime.InteropServices;

static class ReleaseTest
{
    [DllImport("user32.dll")] static extern bool PostMessageW(nint h,int msg,nint wp,nint lp);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll")] static extern bool EnumWindows(Handler callback,nint data);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h,int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h,out Edges r);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint h,ref Point p);
    struct Edges { public int Left,Top,Right,Bottom; public Rectangle Box=>Rectangle.FromLTRB(Left,Top,Right,Bottom); }
    delegate bool Handler(nint h,nint data);
    static bool Ours(nint h, Process process) { GetWindowThreadProcessId(h,out var pid);return pid==process.Id; }
    static List<nint> Windows(Process proc)
    {
        var found=new List<nint>();
        EnumWindows((h,_)=>{if(IsWindowVisible(h)&&Ours(h,proc))found.Add(h);return true;},0);
        return found;
    }
    static async Task Wait(Func<bool> ok,string test,int iterations=70)
    {
        for(int i=0;i<iterations;i++)
        {
            if(ok()){Console.WriteLine("PASS "+test);return;}
            await Task.Delay(90);
        }
        throw new Exception("FAIL "+test);
    }
    static nint Param(nint h,Point pt) {ScreenToClient(h,ref pt);return ((pt.Y & 65535)<<16)|(pt.X & 65535);}
    static async Task Test(Form form,Button button,Process p)
    {
        await Wait(()=>{p.Refresh(); return p.MainWindowHandle!=0 && p.MainWindowTitle.Contains("屏译");},"Release startup",210);
        var home=p.MainWindowHandle;
        var rect=form.Bounds;
        var start=new Point(rect.Left+12,rect.Top+12);
        var end=new Point(rect.Right-12,rect.Bottom-12);
        var click=button.PointToScreen(new Point(button.Width/2,button.Height/2));
        PostMessageW(home,0x312,0x5100,('Q'<<16)|3);
        await Wait(()=>!IsWindowVisible(home)&&Ours(WindowFromPoint(click),p),"Selection hotkey");
        await Task.Delay(200);
        var pick=WindowFromPoint(click);
        if(!Ours(pick,p))throw new Exception("Wrong selector");
        var original=Cursor.Position;
        try
        {
            Cursor.Position=start;
            await Task.Delay(90);
            Console.WriteLine($"Start cursor {Cursor.Position} vs {start}"); start=Cursor.Position; PostMessageW(pick,0x201,1,Param(pick,start));
            await Task.Delay(150);
            Cursor.Position=end;
            await Task.Delay(140);
            Console.WriteLine($"End cursor {Cursor.Position} vs {end}"); end=Cursor.Position; PostMessageW(pick,0x202,0,Param(pick,end));
            await Task.Delay(80);
        }
        finally { Cursor.Position=original; }
        await Task.Delay(520);
        Console.WriteLine("Expected "+Rectangle.FromLTRB(start.X,start.Y,end.X,end.Y));
        foreach(var w in Windows(p)){GetWindowRect(w,out var edges); Console.WriteLine($"Window {w} physical {edges.Box} ex {GetWindowLongW(w,-20):X}");}
        await Wait(()=>Windows(p).Any(h=>
        {
            GetWindowRect(h,out var r);
            return r.Box.Contains(click) && Math.Abs(r.Box.X-start.X)<5 && Math.Abs(r.Box.Width-(end.X-start.X))<5 && (GetWindowLongW(h,-20)&0x80020)==0x80020;
        }),"Selection -> layered transparent HWND at exact drag bounds",18);
        string engine=Path.Combine(Path.GetDirectoryName(p.MainModule!.FileName)!,"offline","translate.exe");
        bool Running()=>Process.GetProcessesByName("translate").Any(proc=>proc.MainModule?.FileName==engine);
        await Wait(Running,"OCR text triggers packaged model");
        await Task.Delay(950);
        var hit=WindowFromPoint(click);
        GetWindowRect(hit,out var wh); GetWindowRect(button.Handle,out var bb);
        Console.WriteLine($"Hit {hit} owner {GetWindowThreadProcessId(hit,out var pid)}/{pid} {wh.Box} want {button.Handle} {bb.Box} at {click}, pid {Environment.ProcessId} app {p.Id}");
        if(hit!=button.Handle) throw new Exception("Mouse hit a different HWND");
        bool clicked=false;
        button.Click+=(_,_)=>clicked=true;
        var pt=Param(hit,click);
        // These messages go only to our own synthetic button, never to a user application.
        original=Cursor.Position;
        try
        {
            Cursor.Position=click;
            PostMessageW(hit,0x201,1,pt);
            PostMessageW(hit,0x202,0,pt);
            await Wait(()=>clicked,"Original button click under foreign overlay");
        }
        finally {Cursor.Position=original;}
        PostMessageW(home,0x312,0x5106,('E'<<16)|3);
        await Wait(()=>IsWindowVisible(home)&&!Running(),"End session + worker exit");
    }

    static async Task CheckButton(Button button)
    {
        var box=button.RectangleToScreen(button.ClientRectangle);
        var click=new Point(box.Left+box.Width/2,box.Top+box.Height/2);
        var pre = WindowFromPoint(click);
        var root=button.FindForm()!;
        GetWindowRect(pre,out var physical);GetWindowThreadProcessId(pre,out var other);
        Console.WriteLine($"Before {click} got {pre} pid {other} rect={physical.Box}, want {button.Handle} rect={box}, owner={root.Handle}, root bounds={root.Bounds}, styles {GetWindowLongW(root.Handle,-20):X}, button visible={button.Visible}");
        if (pre!=button.Handle) throw new Exception("Another window is covering the test.");
        var file=Path.GetFullPath(@"test\DesktopTest\bin\Debug\net8.0-windows10.0.19041.0\DesktopTest.exe");
        using var child=Process.Start(new ProcessStartInfo(file,$"--overlay {box.Left} {box.Top} {box.Width} {box.Height}") {
            UseShellExecute=false, RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true
        })!;
        try
        {
            await Wait(()=>Windows(child).Any(h=>{GetWindowRect(h,out var r);return r.Box.Contains(click);}),"Separate process over test button");
            if(await child.StandardOutput.ReadLineAsync()!="READY") throw new Exception("No overlay");
            var hit=WindowFromPoint(click);
            if(hit!=button.Handle)throw new Exception("Mouse hit a different HWND");
            bool clicked=false;
            button.Click+=(_,_)=>clicked=true;
            PostMessageW(hit,0x00F5,0,0); // BM_CLICK on the verified target
            await Wait(()=>clicked,"Original button received click through foreign window");
        }
        finally {child.StandardInput.Close();await child.WaitForExitAsync();}
    }
    [STAThread] static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var rect=(Screen.AllScreens.FirstOrDefault(s=>!s.Primary)??Screen.PrimaryScreen!).Bounds;
        var form=new Form {Text="屏译测试", AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.None, TopMost=true, Bounds=new Rectangle(rect.X+120,rect.Y+135,620,240),StartPosition=FormStartPosition.Manual,BackColor=Color.White,ShowInTaskbar=false};
        var button=new Button {Text="Open File",Bounds=new Rectangle(35,120,200,70),Font=new Font("Segoe UI",15)};
        var label=new Label {Text="Your project has been saved successfully.", Bounds=new Rectangle(40,42,550,54),Font=new Font("Segoe UI",14)};
        form.Controls.Add(button);form.Controls.Add(label);
        int rc=0;
        form.Shown+=async (_,_)=>{
            form.TopMost=true;
            if (!args.Contains("--drag"))
            {
                try { await Task.Delay(170); await CheckButton(button); }
                catch(Exception e){ Console.WriteLine(e);rc=1; }
                finally {form.Close();}
                return;
            }
            var app=Path.GetFullPath(Path.Combine("便携版","屏译.exe"));
            using var p=Process.Start(new ProcessStartInfo(app){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(app)!})!;
            try {await Test(form,button,p);}
            catch(Exception ex) {Console.WriteLine(ex);rc=1;if(!p.HasExited){using var back=EventWaitHandle.OpenExisting(@"Local\PingYi.Show.1"); back.Set();await Task.Delay(350);p.Refresh();if(p.MainWindowTitle.Contains("屏译")) p.CloseMainWindow();}}
            finally {form.Close();}
        };
        Application.Run(form);
        return rc;
    }
}
