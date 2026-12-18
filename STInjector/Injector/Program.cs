// STInjector: loads a managed DLL into a running Unity/Mono game and calls a static method.
// Usage: STInjector.exe [dllPath] [Namespace] [Class] [Method] [processName]
// Defaults: built-in STHelper.dll, STHelper.Loader.Load(), "Supermarket Together"
// Log: %USERPROFILE%\AppData\LocalLow\DDTNL\Supermarket Together\STInjector.log
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

static class Log
{
    static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "AppData", "LocalLow", "DDTNL", "Supermarket Together", "STInjector.log");

    public static string FilePath => Path;

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, $"==== STInjector run {DateTime.Now:yyyy-MM-dd HH:mm:ss} ====\r\n");
        }
        catch { }
    }

    public static void W(string msg, ConsoleColor? color = null)
    {
        if (color.HasValue) Console.ForegroundColor = color.Value;
        Console.WriteLine(msg);
        if (color.HasValue) Console.ResetColor();
        try { File.AppendAllText(Path, $"{DateTime.Now:HH:mm:ss.fff} {msg}\r\n"); } catch { }
    }
}

static class Program
{
    static int Main(string[] args)
    {
        Log.Start();
        string? dll = args.Length > 0 && args[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? args[0] : null;
        string ns = args.Length > 1 ? args[1] : "STHelper";
        string cls = args.Length > 2 ? args[2] : "Loader";
        string method = args.Length > 3 ? args[3] : "Load";
        string procName = args.Length > 4 ? args[4] : "Supermarket Together";
        int code = 1;
        try
        {
            Log.W($"Injector version 2 (thread-safe loader). OS: {Environment.OSVersion}");
            byte[] modBytes = LoadMod(dll, out string modName);
            var proc = Process.GetProcessesByName(procName).FirstOrDefault()
                       ?? throw new Exception($"'{procName}.exe' is not running. Start the game and load your store first.");
            Log.W($"Found {procName} (PID {proc.Id}, started {proc.StartTime:HH:mm:ss})");
            new MonoInjector(proc).Inject(modBytes, modName, ns, cls, method);
            Log.W("Injected OK. The helper window appears on the next frame. Press F8 in game to toggle it.", ConsoleColor.Green);
            code = 0;
        }
        catch (Exception e)
        {
            Log.W("Failed: " + e.Message, ConsoleColor.Red);
            Log.W(e.ToString());
        }
        Log.W("Log file: " + Log.FilePath);
        if (!Console.IsInputRedirected)
        {
            if (code == 0)
            {
                Console.WriteLine("Closing in 3 seconds...");
                System.Threading.Thread.Sleep(3000);
            }
            else
            {
                Console.WriteLine("Press any key to close.");
                Console.ReadKey(true);
            }
        }
        return code;
    }

    // Order: explicit path > copy built into the exe > STHelper.dll next to the exe.
    static byte[] LoadMod(string? explicitPath, out string name)
    {
        name = "STHelper.dll";
        if (explicitPath != null && File.Exists(explicitPath))
        {
            Log.W("Using mod: " + explicitPath);
            name = Path.GetFileName(explicitPath);
            return File.ReadAllBytes(explicitPath);
        }
        using (var s = typeof(Program).Assembly.GetManifestResourceStream("STHelper.dll"))
        {
            if (s != null)
            {
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                Log.W($"Using built-in mod ({ms.Length} bytes).");
                return ms.ToArray();
            }
        }
        var side = Path.Combine(AppContext.BaseDirectory, "STHelper.dll");
        if (File.Exists(side)) { Log.W("Using mod: " + side); return File.ReadAllBytes(side); }
        throw new FileNotFoundException("Mod DLL not found.");
    }
}

sealed class MonoInjector
{
    readonly IntPtr h;
    readonly Dictionary<string, ulong> fn = new();

    static readonly string[] Needed =
    {
        "mono_get_root_domain", "mono_thread_attach", "mono_thread_detach", "mono_image_open_from_data",
        "mono_assembly_load_from_full", "mono_class_from_name",
        "mono_class_get_method_from_name", "mono_runtime_invoke",
    };

    public MonoInjector(Process p)
    {
        h = Native.OpenProcess(Native.PROCESS_ALL, false, p.Id);
        if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcess failed");

        ProcessModule? mono = null;
        foreach (ProcessModule m in p.Modules)
            if (m.ModuleName.StartsWith("mono", StringComparison.OrdinalIgnoreCase) && m.ModuleName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            { mono = m; break; }
        if (mono == null) throw new Exception("Mono runtime not found in the game process (is it still loading?).");
        Log.W($"Mono: {mono.FileName} @ 0x{(ulong)mono.BaseAddress:X}");

        var exports = PeExports.Read(mono.FileName!);
        foreach (var name in Needed)
        {
            if (!exports.TryGetValue(name, out var rva)) throw new Exception("Missing Mono export: " + name);
            fn[name] = (ulong)mono.BaseAddress + rva;
            Log.W($"  {name,-34} 0x{fn[name]:X}");
        }
    }

    public void Inject(byte[] assembly, string fileName, string ns, string cls, string method)
    {
        var data = new List<byte>();
        int Put(byte[] b) { int off = data.Count; data.AddRange(b); while (data.Count % 16 != 0) data.Add(0); return off; }
        int Str(string s) => Put(Encoding.UTF8.GetBytes(s + "\0"));

        int oAsm = Put(assembly);
        int oName = Str(fileName);
        int oNs = Str(ns);
        int oCls = Str(cls);
        int oMeth = Str(method);
        int oSlots = Put(new byte[8 * 12]);
        // slots: 0 domain, 1 thread, 2 image, 3 assembly, 4 class, 5 method, 6 exc, 7 status1, 8 status2, 9 done-marker

        ulong dataBase = Alloc((uint)data.Count, Native.PAGE_READWRITE);
        Write(dataBase, data.ToArray());
        ulong S(int i) => dataBase + (ulong)oSlots + (ulong)(i * 8);
        Log.W($"Data block @ 0x{dataBase:X} ({data.Count} bytes)");

        // Loader stub. Everything runs on one thread; the thread is ALWAYS detached from Mono before it exits
        // (a dead thread still registered with Mono makes the next garbage collection crash the game).
        var a = new Asm();
        a.SubRsp28();
        a.MovRax(fn["mono_get_root_domain"]); a.CallRax(); a.StoreRax(S(0)); a.Jz("exit");
        a.MovRcxRax(); a.MovRax(fn["mono_thread_attach"]); a.CallRax(); a.StoreRax(S(1)); a.Jz("exit");
        a.MovRcx(dataBase + (ulong)oAsm); a.MovRdx((ulong)assembly.Length); a.MovR8(1); a.MovR9(S(7));
        a.MovRax(fn["mono_image_open_from_data"]); a.CallRax(); a.StoreRax(S(2)); a.Jz("detach");
        a.MovRcxRax(); a.MovRdx(dataBase + (ulong)oName); a.MovR8(S(8)); a.MovR9(0);
        a.MovRax(fn["mono_assembly_load_from_full"]); a.CallRax(); a.StoreRax(S(3)); a.Jz("detach");
        a.LoadRax(S(2)); a.MovRcxRax(); a.MovRdx(dataBase + (ulong)oNs); a.MovR8(dataBase + (ulong)oCls);
        a.MovRax(fn["mono_class_from_name"]); a.CallRax(); a.StoreRax(S(4)); a.Jz("detach");
        a.MovRcxRax(); a.MovRdx(dataBase + (ulong)oMeth); a.MovR8(0);
        a.MovRax(fn["mono_class_get_method_from_name"]); a.CallRax(); a.StoreRax(S(5)); a.Jz("detach");
        a.MovRcxRax(); a.MovRdx(0); a.MovR8(0); a.MovR9(S(6));
        a.MovRax(fn["mono_runtime_invoke"]); a.CallRax();
        a.Label("detach");
        a.LoadRax(S(1)); a.MovRcxRax(); a.MovRax(fn["mono_thread_detach"]); a.CallRax();
        a.MovRax(1); a.StoreRax(S(9));
        a.Label("exit");
        a.AddRsp28(); a.Ret();
        var code = a.Build();

        ulong codeBase = Alloc((uint)code.Length, Native.PAGE_READWRITE);
        Write(codeBase, code);
        Native.VirtualProtectEx(h, (IntPtr)codeBase, (UIntPtr)code.Length, Native.PAGE_EXECUTE_READ, out _);
        Log.W($"Loader stub @ 0x{codeBase:X} ({code.Length} bytes)");

        Log.W("Running loader thread in the game...");
        var th = Native.CreateRemoteThread(h, IntPtr.Zero, UIntPtr.Zero, (IntPtr)codeBase, IntPtr.Zero, 0, out uint tid);
        if (th == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRemoteThread failed");
        uint wait = Native.WaitForSingleObject(th, 20000);
        Native.GetExitCodeThread(th, out uint exitCode);
        Native.CloseHandle(th);
        Log.W($"Loader thread {tid} finished: wait=0x{wait:X} exit=0x{exitCode:X}");
        if (wait != 0) throw new Exception("Loader thread timed out (game may be frozen).");

        string[] names = { "domain", "thread", "image", "assembly", "class", "method", "exception", "imageStatus", "asmStatus", "detached" };
        var vals = new ulong[10];
        for (int i = 0; i < 10; i++) { vals[i] = ReadU64(S(i)); Log.W($"  {names[i],-12} 0x{vals[i]:X}"); }

        string[] steps = { "get root domain", "attach thread", "open image (bad DLL?)", "load assembly", $"find class {ns}.{cls}", $"find method {method}()" };
        for (int i = 0; i < 6; i++)
            if (vals[i] == 0) throw new Exception($"Step failed: {steps[i]}");
        if (vals[6] != 0) throw new Exception($"{cls}.{method}() threw a managed exception (see STHelper.log / Player.log).");
        if (vals[9] != 1) throw new Exception("Loader thread did not detach from Mono.");

        Native.VirtualFreeEx(h, (IntPtr)codeBase, UIntPtr.Zero, Native.MEM_RELEASE);
        // data block is kept: Mono keeps referencing the image bytes.
    }

    ulong Alloc(uint size, uint protect)
    {
        var p = Native.VirtualAllocEx(h, IntPtr.Zero, (UIntPtr)size, Native.MEM_COMMIT | Native.MEM_RESERVE, protect);
        if (p == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualAllocEx failed");
        return (ulong)p;
    }
    void Write(ulong addr, byte[] b)
    {
        if (!Native.WriteProcessMemory(h, (IntPtr)addr, b, (UIntPtr)b.Length, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "WriteProcessMemory failed");
    }
    ulong ReadU64(ulong addr)
    {
        var b = new byte[8];
        Native.ReadProcessMemory(h, (IntPtr)addr, b, (UIntPtr)8, out _);
        return BitConverter.ToUInt64(b, 0);
    }
}

// Minimal x64 emitter with named labels.
sealed class Asm
{
    readonly List<byte> c = new();
    readonly List<(int pos, string label)> fix = new();
    readonly Dictionary<string, int> labels = new();
    void B(params byte[] b) => c.AddRange(b);
    void Q(ulong v) => c.AddRange(BitConverter.GetBytes(v));
    public void SubRsp28() => B(0x48, 0x83, 0xEC, 0x28);
    public void AddRsp28() => B(0x48, 0x83, 0xC4, 0x28);
    public void Ret() => B(0xC3);
    public void MovRax(ulong v) { B(0x48, 0xB8); Q(v); }
    public void MovRcx(ulong v) { B(0x48, 0xB9); Q(v); }
    public void MovRdx(ulong v) { B(0x48, 0xBA); Q(v); }
    public void MovR8(ulong v) { B(0x49, 0xB8); Q(v); }
    public void MovR9(ulong v) { B(0x49, 0xB9); Q(v); }
    public void MovRcxRax() => B(0x48, 0x89, 0xC1);
    public void CallRax() => B(0xFF, 0xD0);
    public void StoreRax(ulong addr) { B(0x48, 0xA3); Q(addr); }   // mov [moffs64], rax
    public void LoadRax(ulong addr) { B(0x48, 0xA1); Q(addr); }    // mov rax, [moffs64]
    public void Jz(string label) { B(0x48, 0x85, 0xC0, 0x0F, 0x84); fix.Add((c.Count, label)); B(0, 0, 0, 0); } // test rax,rax; jz
    public void Label(string name) => labels[name] = c.Count;
    public byte[] Build()
    {
        var arr = c.ToArray();
        foreach (var (pos, label) in fix)
            BitConverter.GetBytes(labels[label] - (pos + 4)).CopyTo(arr, pos);
        return arr;
    }
}

static class PeExports
{
    public static Dictionary<string, uint> Read(string path)
    {
        var f = File.ReadAllBytes(path);
        int pe = BitConverter.ToInt32(f, 0x3C);
        ushort nSect = BitConverter.ToUInt16(f, pe + 6);
        ushort optSize = BitConverter.ToUInt16(f, pe + 20);
        int opt = pe + 24;
        bool pe32plus = BitConverter.ToUInt16(f, opt) == 0x20B;
        int dirs = opt + (pe32plus ? 112 : 96);
        uint expRva = BitConverter.ToUInt32(f, dirs);
        int sect = opt + optSize;

        int Off(uint rva)
        {
            for (int i = 0; i < nSect; i++)
            {
                int s = sect + i * 40;
                uint va = BitConverter.ToUInt32(f, s + 12), vs = BitConverter.ToUInt32(f, s + 8), raw = BitConverter.ToUInt32(f, s + 20);
                if (rva >= va && rva < va + Math.Max(vs, BitConverter.ToUInt32(f, s + 16))) return (int)(rva - va + raw);
            }
            throw new Exception("bad RVA");
        }

        int e = Off(expRva);
        uint nNames = BitConverter.ToUInt32(f, e + 24);
        int funcs = Off(BitConverter.ToUInt32(f, e + 28));
        int names = Off(BitConverter.ToUInt32(f, e + 32));
        int ords = Off(BitConverter.ToUInt32(f, e + 36));
        var r = new Dictionary<string, uint>();
        for (int i = 0; i < nNames; i++)
        {
            int no = Off(BitConverter.ToUInt32(f, names + i * 4));
            int end = Array.IndexOf(f, (byte)0, no);
            string n = Encoding.ASCII.GetString(f, no, end - no);
            ushort ord = BitConverter.ToUInt16(f, ords + i * 2);
            r[n] = BitConverter.ToUInt32(f, funcs + ord * 4);
        }
        return r;
    }
}

static class Native
{
    public const uint PROCESS_ALL = 0x001F0FFF;
    public const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000;
    public const uint PAGE_READWRITE = 0x04, PAGE_EXECUTE_READ = 0x20;
    [DllImport("kernel32", SetLastError = true)] public static extern IntPtr OpenProcess(uint a, bool i, int pid);
    [DllImport("kernel32", SetLastError = true)] public static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr a, UIntPtr s, uint t, uint p);
    [DllImport("kernel32", SetLastError = true)] public static extern bool VirtualFreeEx(IntPtr h, IntPtr a, UIntPtr s, uint t);
    [DllImport("kernel32", SetLastError = true)] public static extern bool VirtualProtectEx(IntPtr h, IntPtr a, UIntPtr s, uint np, out uint op);
    [DllImport("kernel32", SetLastError = true)] public static extern bool WriteProcessMemory(IntPtr h, IntPtr a, byte[] b, UIntPtr s, out UIntPtr w);
    [DllImport("kernel32", SetLastError = true)] public static extern bool ReadProcessMemory(IntPtr h, IntPtr a, byte[] b, UIntPtr s, out UIntPtr r);
    [DllImport("kernel32", SetLastError = true)] public static extern IntPtr CreateRemoteThread(IntPtr h, IntPtr sa, UIntPtr ss, IntPtr start, IntPtr p, uint f, out uint id);
    [DllImport("kernel32")] public static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32")] public static extern bool GetExitCodeThread(IntPtr h, out uint code);
    [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
}
