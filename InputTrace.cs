using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Text;

namespace WindowPeek
{
    internal static class InputTrace
    {
        private static string file;
        private static int pid, skipped;
        private static readonly Queue<string> pending = new Queue<string>();
        private static bool writing;
        internal static bool Enabled { get; private set; }
        internal static string FilePath { get { return file; } }
        internal static void Open(string path)
        {
            file = path;
            using (var process=Process.GetCurrentProcess()) pid=process.Id;
            Enabled=true;
            Write("WindowPeek "+typeof(InputTrace).Assembly.GetName().Version+" start");
        }

        internal static void Close()
        {
            Enabled=false;
            Flush();
        }

        internal static void Write(string message)
        {
            if (!Enabled) return;
            string line=String.Format("{0:yyyy-MM-dd HH:mm:ss.fff zzz} pid={1} {2}",DateTimeOffset.Now,pid,message);
            lock (pending)
            {
                if (pending.Count>=2048) { skipped++; return; }
                pending.Enqueue(line);
                if (writing) return;
                writing=true;
                ThreadPool.QueueUserWorkItem(delegate { Drain(); });
            }
        }

        internal static void Flush()
        {
            lock (pending) while (writing) Monitor.Wait(pending);
        }

        private static void Drain()
        {
            while (true)
            {
                string[] batch;
                int dropped;
                lock (pending)
                {
                    if (pending.Count==0) { writing=false; Monitor.PulseAll(pending); return; }
                    batch=pending.ToArray(); pending.Clear();
                    dropped=skipped; skipped=0;
                }
                Append(batch,dropped);
            }
        }

        private static void Append(string[] batch,int dropped)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var info=new FileInfo(file);
                if (info.Exists && info.Length>=1024*1024)
                {
                    string previous=file+".previous";
                    if (File.Exists(previous)) File.Replace(file,previous,null);
                    else File.Move(file,previous);
                }
                using (var stream=new FileStream(file,FileMode.Append,FileAccess.Write,FileShare.ReadWrite | FileShare.Delete))
                using (var writer=new StreamWriter(stream,new UTF8Encoding(false)))
                {
                    foreach (string line in batch) writer.WriteLine(line);
                    if (dropped>0) writer.WriteLine("log queue full; skipped "+dropped+" entries");
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
