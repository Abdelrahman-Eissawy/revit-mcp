// Revit MCP Bridge: a small add-in that lets a local MCP server (and so Claude) run C# inside Revit.
// It listens on 127.0.0.1 only and needs a token that is stored in your own user profile:
//   %APPDATA%\RevitMcpBridge\<Revit year>\port.txt, token.txt, bridge.log
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitMcpBridge
{
    public class Job
    {
        public string Id; public string Code; public string Members; public string[] Usings; public Dictionary<string, object> Args;
        public string State = "queued"; public object Result; public string Error; public StringBuilder Log = new StringBuilder();
        public DateTime Started; public double Secs; public ManualResetEventSlim Done = new ManualResetEventSlim(false);
    }

    public class App : IExternalApplication
    {
        static bool _started;
        public Result OnStartup(UIControlledApplication a) { a.Idling += FirstIdle; return Result.Succeeded; }
        void FirstIdle(object sender, Autodesk.Revit.UI.Events.IdlingEventArgs e)
        {
            var uiapp = (UIApplication)sender;
            uiapp.Idling -= FirstIdle;
            if (_started) return;
            _started = true;
            Bridge.Start(uiapp);
        }
        public Result OnShutdown(UIControlledApplication a) { Bridge.Stop(); return Result.Succeeded; }
    }

    public class Handler : IExternalEventHandler
    {
        public void Execute(UIApplication uiapp) { Job job; while (Bridge.Queue.TryDequeue(out job)) Bridge.RunJob(uiapp, job); }
        public string GetName() { return "RevitMcpBridge"; }
    }

    public static class Bridge
    {
        public const string Version = "1.0.0";
        public static string Dir;
        public static ConcurrentQueue<Job> Queue = new ConcurrentQueue<Job>();
        public static ConcurrentDictionary<string, Job> Jobs = new ConcurrentDictionary<string, Job>();
        static ExternalEvent _ev; static TcpListener _tl; static string _token; static int _port; static Thread _th;
        static string _revit = "", _year = "";

        public static void Start(UIApplication uiapp)
        {
            if (_tl != null) return;
            _year = uiapp.Application.VersionNumber;
            _revit = uiapp.Application.VersionName + " " + uiapp.Application.SubVersionNumber;
            Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevitMcpBridge", _year);
            Directory.CreateDirectory(Dir);
            var tf = Path.Combine(Dir, "token.txt");
            if (!File.Exists(tf)) File.WriteAllText(tf, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
            _token = File.ReadAllText(tf).Trim();
            _ev = ExternalEvent.Create(new Handler());
            for (int p = 47850; p < 47890; p++)
            {
                try { _tl = new TcpListener(IPAddress.Loopback, p); _tl.Start(); _port = p; break; }
                catch { _tl = null; }
            }
            if (_tl == null) { Log("No free port between 47850 and 47889"); return; }
            File.WriteAllText(Path.Combine(Dir, "port.txt"), _port.ToString());
            _th = new Thread(Loop) { IsBackground = true, Name = "RevitMcpBridge" };
            _th.Start();
            Log("Bridge " + Version + " started on 127.0.0.1:" + _port + " | " + _revit);
        }

        public static void Stop()
        {
            var tl = _tl; _tl = null;
            try { if (tl != null) tl.Stop(); } catch { }
            try { if (Dir != null) File.Delete(Path.Combine(Dir, "port.txt")); } catch { }
            Log("Bridge stopped");
        }

        public static void Log(string s)
        {
            try { if (Dir != null) File.AppendAllText(Path.Combine(Dir, "bridge.log"), DateTime.Now.ToString("s") + " " + s + Environment.NewLine); } catch { }
        }

        static void Loop()
        {
            while (_tl != null)
            {
                try { var c = _tl.AcceptTcpClient(); ThreadPool.QueueUserWorkItem(_ => Serve(c)); }
                catch { if (_tl == null) break; }
            }
        }

        static void Serve(TcpClient c)
        {
            using (c)
            using (var ns = c.GetStream())
            using (var rd = new StreamReader(ns, new UTF8Encoding(false)))
            using (var wr = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true })
            {
                string reply;
                try
                {
                    var r = Json.Parse(rd.ReadLine());
                    object tk;
                    if (!r.TryGetValue("token", out tk) || (tk as string) != _token) reply = Err("bad token");
                    else reply = Handle(r);
                }
                catch (Exception ex) { reply = Err(ex.Message); }
                wr.WriteLine(reply);
            }
        }

        static string Err(string m) { return Json.Write(new Dictionary<string, object> { { "error", m } }); }
        static object Get(Dictionary<string, object> r, string k) { object v; return r.TryGetValue(k, out v) ? v : null; }

        static string Handle(Dictionary<string, object> r)
        {
            var op = Get(r, "op") as string;
            if (op == "status")
                return Json.Write(new Dictionary<string, object> { { "bridge", Version }, { "revit", _revit }, { "year", _year }, { "port", _port },
                    { "csharp", Compiler.Language }, { "queued", Queue.Count }, { "running", Jobs.Values.Count(j => j.State == "running") } });
            if (op == "job")
            {
                Job j;
                if (!Jobs.TryGetValue(Get(r, "job") as string ?? "", out j)) return Err("unknown job");
                return JobJson(j);
            }
            if (op == "exec")
            {
                var j = new Job { Id = Guid.NewGuid().ToString("N").Substring(0, 12), Code = Get(r, "code") as string ?? "", Members = Get(r, "members") as string };
                var us = Get(r, "usings") as List<object>;
                if (us != null) j.Usings = us.Select(x => x == null ? null : x.ToString()).ToArray();
                j.Args = Get(r, "args") as Dictionary<string, object> ?? new Dictionary<string, object>();
                double wait = 50; var w = Get(r, "wait"); if (w != null) wait = Convert.ToDouble(w);
                Jobs[j.Id] = j; Queue.Enqueue(j); _ev.Raise();
                j.Done.Wait(TimeSpan.FromSeconds(Math.Max(0, wait)));
                if (!j.Done.IsSet) return Json.Write(new Dictionary<string, object> { { "pending", true }, { "job", j.Id },
                    { "note", "Still running, or Revit is busy or showing a dialog. Poll with revit_job." } });
                return JobJson(j);
            }
            return Err("unknown op");
        }

        static string JobJson(Job j)
        {
            var d = new Dictionary<string, object> { { "job", j.Id }, { "state", j.State }, { "secs", Math.Round(j.Secs, 1) }, { "log", j.Log.ToString() } };
            if (j.Error != null) d["error"] = j.Error;
            if (j.State == "done") d["result"] = Plain(j.Result, 0);
            try { return Json.Write(d); } catch (Exception ex) { d["result"] = "could not serialize the result: " + ex.Message; return Json.Write(d); }
        }

        static object Plain(object o, int depth)
        {
            if (o == null) return null;
            if (depth > 8) return o.ToString();
            if (o is string || o is bool || o is int || o is long || o is double || o is float || o is decimal) return o;
#if NET48
            if (o is ElementId) return ((ElementId)o).IntegerValue;
#else
            if (o is ElementId) return ((ElementId)o).Value;
#endif
            if (o is XYZ) { var p = (XYZ)o; return new List<object> { p.X, p.Y, p.Z }; }
            if (o is IDictionary) { var r = new Dictionary<string, object>(); foreach (DictionaryEntry kv in (IDictionary)o) r[kv.Key.ToString()] = Plain(kv.Value, depth + 1); return r; }
            if (o is IEnumerable) { var r = new List<object>(); foreach (var x in (IEnumerable)o) r.Add(Plain(x, depth + 1)); return r; }
            return o.ToString();
        }

        public static void RunJob(UIApplication uiapp, Job j)
        {
            j.State = "running"; j.Started = DateTime.Now;
            try
            {
                var mi = Compiler.Compile(j.Code, j.Members, j.Usings);
                var uidoc = uiapp.ActiveUIDocument;
                j.Result = mi.Invoke(null, new object[] { uiapp, uidoc == null ? null : uidoc.Document, j.Args, j.Log });
                j.State = "done";
            }
            catch (TargetInvocationException tie) { j.State = "error"; j.Error = tie.InnerException == null ? tie.Message : tie.InnerException.ToString(); }
            catch (Exception ex) { j.State = "error"; j.Error = ex.Message; }
            j.Secs = (DateTime.Now - j.Started).TotalSeconds;
            j.Done.Set();
            Log("job " + j.Id + " " + j.State + " " + Math.Round(j.Secs, 1) + "s");
            if (Jobs.Count > 200) foreach (var old in Jobs.Values.Where(x => x.Done.IsSet).OrderBy(x => x.Started).Take(100)) { Job gone; Jobs.TryRemove(old.Id, out gone); }
        }
    }
}
