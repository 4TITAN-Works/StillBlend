using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace StillBlend
{
    // DLSS 5 Video Player 0.30.0, docs/USAGE.md, "What dlss5-convert runs".
    // No installation, settings writes or global process operations.
    public static class Renderer
    {
        private const string PlayerName = "DLSSVideoPlayer.exe";

        public static bool IsPlayer(string exe)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(exe) || !Path.IsPathRooted(exe) ||
                    !String.Equals(Path.GetFileName(exe), PlayerName, StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(exe)) return false;
                string dir = Path.GetDirectoryName(Path.GetFullPath(exe));
                string rt = Path.Combine(dir, "neural-runtime");
                return File.Exists(Path.Combine(dir, "ffmpeg.exe")) &&
                       File.Exists(Path.Combine(dir, "ffprobe.exe")) &&
                       File.Exists(Path.Combine(dir, "nvngx_dlss.dll")) &&
                       File.Exists(Path.Combine(rt, "NeuralWorker.exe")) &&
                       File.Exists(Path.Combine(rt, "nvngx_dlssnr.dll")) &&
                       File.Exists(Path.Combine(rt, "renodx-dlss5.addon64"));
            }
            catch (Exception) { return false; }
        }

        // Only package directories in known locations and at most one nested
        // package (the full archive contains an "upscaling" subfolder).
        private static string[] Packages(string dir)
        {
            try
            {
                if (String.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return new string[0];
                var packages = new List<string>();
                foreach (string d in Directory.EnumerateDirectories(dir, "dlss*", SearchOption.TopDirectoryOnly))
                {
                    if (Path.GetFileName(d).IndexOf("player", StringComparison.OrdinalIgnoreCase) < 0 ||
                        (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                    packages.Add(d);
                }
                packages.Sort(StringComparer.OrdinalIgnoreCase);
                packages.Reverse();
                return packages.ToArray();
            }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        public static string FindPlayer()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string downloads = Path.Combine(home, "Downloads");
            string here = AppDomain.CurrentDomain.BaseDirectory;
            string portable = Path.Combine(here, PlayerName);
            if (IsPlayer(portable)) return portable;
            string known = Path.Combine(downloads, "dlss5-video-player-v0.30.0-win64",
                "DLSSVideoPlayer-v0.30.0-upscaling-win64", PlayerName);
            if (IsPlayer(known)) return known;
            foreach (string folder in new[] {here, downloads,
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)})
            {
                foreach (string pkg in Packages(folder))
                {
                    string candidate = Path.Combine(pkg, PlayerName);
                    if (IsPlayer(candidate)) return candidate;
                    foreach (string child in Packages(pkg))
                    {
                        candidate = Path.Combine(child, PlayerName);
                        if (IsPlayer(candidate)) return candidate;
                    }
                }
            }
            return String.Empty;
        }

        // Files are absolute .png names, never trailing backslashes or switches.
        private static string Png(string file)
        {
            if (String.IsNullOrWhiteSpace(file) || file.IndexOfAny(new[] {'"', '\r', '\n', '\0'}) >= 0 ||
                !String.Equals(Path.GetExtension(file), ".png", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Für den Renderer wird eine PNG-Datei benötigt.");
            return Path.GetFullPath(file);
        }

        private static string Arguments(string input, string output, string preset, string network)
        {
            string args = "--render \"" + Png(input) + "\" --stages nr --processing-scale 100";
            if (!String.IsNullOrEmpty(preset))
            {
                if (preset != "gentle" && preset != "standard" && preset != "strong" && preset != "detail-only")
                    throw new ArgumentException("Unbekanntes DLSS-Profil.");
                args += " --preset " + preset;
            }
            if (!String.IsNullOrEmpty(network))
            {
                if (network != "a" && network != "b") throw new ArgumentException("Unbekanntes DLSS-Netzwerk.");
                args += " --network " + network;
            }
            return args + " --out \"" + Png(output) + "\"";
        }

        private sealed class Output
        {
            public string Last = "", Error = "", Progress = "";
            public int Closed;
            private static readonly Regex Percent = new Regex(@"\b(100|\d{1,2})(?:[,.]\d+)?\s*%");
            public void Read(object sender, DataReceivedEventArgs e)
            {
                if (e.Data == null) { Interlocked.Increment(ref Closed); return; }
                string s = e.Data.Trim();
                if (s.Length == 0) return;
                if (s.Length > 420) s = s.Substring(0, 420) + "…";
                lock (this)
                {
                    Last = s;
                    if (s.StartsWith("refused:", StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith("failed:", StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith("error:", StringComparison.OrdinalIgnoreCase))
                        Error = s;
                    Match m = Percent.Match(s);
                    if (m.Success) Progress = "DLSS berechnet das Bild · " + m.Groups[1].Value + " %";
                }
            }
        }

        // Private, unnamed job for this invocation and its own FFmpeg / neural
        // workers. Existing player windows never belong to this job.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
        [DllImport("kernel32.dll")]
        private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

        private static void Stop(Process child, SafeFileHandle job, bool assigned)
        {
            if (child.HasExited) return;
            if (!assigned || !TerminateJobObject(job, 5))
            {
                try { child.Kill(); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { if (!child.HasExited) throw; }
            }
            if (!child.WaitForExit(5000))
                throw new InvalidOperationException("Der Renderer reagiert noch nicht auf den Abbruch.");
        }

        private static string Failure(int code, string detail)
        {
            string info = detail.ToLowerInvariant();
            string msg;
            if (info.Contains("busy") || info.Contains("already in use"))
                msg = "DLSS ist belegt. Schließe den Video Player oder warte, bis der andere Auftrag fertig ist.";
            else if (info.Contains("out of memory") || info.Contains("out of video memory"))
                msg = "Zu wenig Speicher für diese Auflösung. Schließe andere GPU-Anwendungen oder verwende ein kleineres Foto.";
            else if (info.Contains("dimension") || info.Contains("too large") || info.Contains("too small"))
                msg = "Der Renderer unterstützt diese Bildgröße nicht. Versuche ein anderes Format oder eine andere Auflösung.";
            else if (info.Contains("driver"))
                msg = "Prüfe, ob der installierte NVIDIA-Treiber die verwendete DLSS-Version unterstützt.";
            else if (code == 2)
                msg = "Diese Player-Version versteht den Renderbefehl nicht. Verwende das vollständige Paket 0.30.0.";
            else if (code == 3)
                msg = "Der Player hat den Auftrag abgelehnt. Prüfe, ob die komplette DLSS-Laufzeitumgebung verfügbar ist.";
            else
                msg = "Das Bild konnte nicht berechnet werden (Player-Code " + code + ").";
            return String.IsNullOrEmpty(detail) ? msg : msg + Environment.NewLine + Environment.NewLine + detail;
        }

        public static string Render(string exe, string inputPng, string outputPng, string preset, string network,
            CancellationToken cancel, Action<string> status)
        {
            cancel.ThrowIfCancellationRequested();
            if (!IsPlayer(exe)) throw new InvalidOperationException(
                "Wähle die DLSSVideoPlayer.exe aus dem vollständigen Player-Paket mit dem Ordner neural-runtime.");
            string args = Arguments(inputPng, outputPng, preset, network);
            if (!File.Exists(inputPng)) throw new InvalidOperationException("Die Eingabe für DLSS fehlt.");
            if (File.Exists(outputPng) || Directory.Exists(outputPng))
                throw new InvalidOperationException("Das temporäre Ausgabeziel ist bereits belegt.");
            var start = new ProcessStartInfo(Path.GetFullPath(exe), args) {
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(exe)),
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            if (status != null) status("DLSS berechnet das Bild …");
            var reader = new Output();
            using (var job = CreateJobObject(IntPtr.Zero, null))
            using (var child = new Process { StartInfo = start })
            {
                child.OutputDataReceived += reader.Read;
                child.ErrorDataReceived += reader.Read;
                bool started = false, assigned = false;
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    started = child.Start();
                    if (!started) throw new InvalidOperationException("Der DLSS-Player konnte nicht gestartet werden.");
                    assigned = !job.IsInvalid && AssignProcessToJobObject(job, child.Handle);
                    child.BeginOutputReadLine();
                    child.BeginErrorReadLine();
                    string previous = "";
                    while (!child.WaitForExit(120))
                    {
                        cancel.ThrowIfCancellationRequested();
                        string progress;
                        lock (reader) progress = reader.Progress;
                        if (status != null && previous != progress)
                        {
                            previous = progress;
                            status(progress);
                        }
                    }
                    // Bound the drain if another process inherited a pipe.
                    SpinWait.SpinUntil(delegate { return Volatile.Read(ref reader.Closed) == 2; }, 1500);
                    cancel.ThrowIfCancellationRequested();
                    int code = child.ExitCode;
                    if (code == 5) throw new OperationCanceledException("DLSS abgebrochen.", cancel);
                    if (code != 0)
                    {
                        string detail;
                        lock (reader) detail = reader.Error.Length > 0 ? reader.Error : reader.Last;
                        throw new InvalidOperationException(Failure(code, detail));
                    }
                    if (!File.Exists(outputPng) || new FileInfo(outputPng).Length < 24)
                        throw new InvalidOperationException("DLSS hat keine lesbare PNG-Datei ausgegeben.");
                    return "Berechnet";
                }
                catch (Win32Exception e)
                {
                    throw new InvalidOperationException("Windows konnte den DLSS-Player nicht ausführen. " + e.Message, e);
                }
                finally
                {
                    if (started && !child.HasExited) Stop(child, job, assigned);
                }
            }
        }
    }
}
