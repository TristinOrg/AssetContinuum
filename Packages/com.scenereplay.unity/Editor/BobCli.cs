using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace SceneReplay.Unity.Editor
{
    // Local configuration is the trust boundary. Neither a scene nor an agent chooses an executable or writes scripts.
    internal sealed class BobCli
    {
        readonly string executable;
        readonly int timeout;
        readonly CancellationToken cancellation;
        internal readonly string Version;
        internal static string Hash(byte[] data)
        {
            using var sha=SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
        }
        internal static string Hash(string data)=>Hash(Encoding.UTF8.GetBytes(data));
        internal static bool Identifier(string name)=>name!=null && Regex.IsMatch(name,@"\A[A-Za-z_][A-Za-z_0-9]{0,127}\z");

        internal BobCli(int seconds,CancellationToken token)
        {
            timeout=seconds;
            cancellation=token;
            if (seconds<1 || seconds>120) throw new ArgumentException("Timeout must be 1..120 seconds.");
            executable=Environment.GetEnvironmentVariable("SCENEREPLAY_BOB");
            if (string.IsNullOrEmpty(executable))
            {
                string file=Path.DirectorySeparatorChar=='\\' ? "bob.exe" : "bob";
                executable=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
                    .Where(Path.IsPathFullyQualified).Select(d=>Path.Combine(d,file)).FirstOrDefault(File.Exists);
            }
            if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
                throw new FileNotFoundException("shape.bob.unavailable: Set SCENEREPLAY_BOB to the absolute Bob executable path.");
            Version=Run("--version",Path.GetTempPath()).Split('\n')[0].Trim();
            if (Version!="bob 1.3.3") throw new NotSupportedException("shape.bob.version: Expected bob 1.3.3, got "+Version);
        }

        string Run(string args,string directory)
        {
            cancellation.ThrowIfCancellationRequested();
            using var process=new Process { StartInfo=new ProcessStartInfo(executable,args) {
                WorkingDirectory=directory,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardError=true,RedirectStandardOutput=true }};
            process.Start();
            var stdout=process.StandardOutput.ReadToEndAsync();
            var stderr=process.StandardError.ReadToEndAsync();
            var watch=Stopwatch.StartNew();
            try
            {
                while (!process.WaitForExit(40))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!UnityEngine.Application.isBatchMode && watch.ElapsedMilliseconds>400 &&
                        EditorUtility.DisplayCancelableProgressBar("SceneReplay","Generating Bob candidate",
                            (float)watch.Elapsed.TotalSeconds/timeout)) throw new OperationCanceledException();
                    if (watch.Elapsed.TotalSeconds>=timeout) throw new TimeoutException("shape.bob.timeout: Bob CLI timed out.");
                }
                string output=stdout.GetAwaiter().GetResult();
                string error=stderr.GetAwaiter().GetResult();
                if (process.ExitCode!=0)
                    throw new InvalidOperationException($"shape.bob.process: Bob exit {process.ExitCode}: "+new string((error+output).Take(1500).ToArray()));
                return output;
            }
            finally
            {
                if (!UnityEngine.Application.isBatchMode && watch.ElapsedMilliseconds>400) EditorUtility.ClearProgressBar();
                if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
            }
        }

        // Numeric JSON may round a float differently when replayed outside Unity.
        internal static JObject Literals(JObject values)
        {
            var result=new JObject();
            foreach (var p in values.Properties())
            {
                if (!Identifier(p.Name)) throw new ArgumentException("Invalid Bob parameter.");
                result[p.Name]=((double)p.Value).ToString("R",CultureInfo.InvariantCulture);
            }
            return result;
        }

        internal byte[] Generate(byte[] source,JObject values,out JObject literals)
        {
            string dir=Path.Combine(Path.GetTempPath(),"sr-bob-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllBytes(Path.Combine(dir,"model.pipe"),source);
                string args="eval model.pipe --scene --out mesh.obj";
                literals=Literals(values);
                foreach (var p in literals.Properties()) args+=" --set "+p.Name+"="+(string)p.Value;
                Run(args,dir);
                var output=new FileInfo(Path.Combine(dir,"mesh.obj"));
                if (!output.Exists || output.Length==0 || output.Length>64000000) throw new InvalidDataException("shape.bob.output: Invalid Bob output size.");
                return File.ReadAllBytes(output.FullName);
            }
            finally { Directory.Delete(dir,true); }
        }

        internal static byte[] Source(string name,string extension)
        {
            string root=Environment.GetEnvironmentVariable("SCENEREPLAY_BOB_RECIPES");
            if (!Identifier(name) || string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
                throw new ArgumentException("shape.bob.trust: Use an approved recipe ID and configure SCENEREPLAY_BOB_RECIPES.");
            var file=new FileInfo(Path.Combine(root,name+extension));
            if (!file.Exists || file.Length>16000000 || (file.Attributes & FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("shape.bob.source: Missing, linked or oversized recipe: "+file.Name);
            return File.ReadAllBytes(file.FullName);
        }
    }
}
