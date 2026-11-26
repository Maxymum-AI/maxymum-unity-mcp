// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Text;

namespace Maxymum.Mcp.Relay
{
    /// <summary>
    /// The relay as a program, <c>mono maxymum-mcp-relay.exe --project &lt;project folder&gt;</c>. The editor
    /// builds it from these sources and the MCP client starts it. Inside the editor this class is compiled and
    /// never run.
    /// </summary>
    internal static class RelayProgram
    {
        /// <summary>The line the program prints for <c>--version</c>.</summary>
        internal const string VersionLine = "maxymum-mcp-relay " + McpRelay.Version;

        public static int Main(string[] args)
        {
            string project = null;
            string logPath = null;
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--version")
                {
                    // The builder runs this to prove a fresh build starts on this Mono.
                    Console.Out.WriteLine(VersionLine);
                    return 0;
                }
                if (args[i] == "--project" && i + 1 < args.Length) project = args[++i];
                else if (args[i] == "--log" && i + 1 < args.Length) logPath = args[++i];
            }
            if (string.IsNullOrEmpty(project))
            {
                Console.Error.WriteLine("maxymum-mcp-relay: --project <Unity project folder> is required.");
                return 2;
            }
            project = Path.GetFullPath(project);
            if (logPath == null) logPath = Path.Combine(project, "Library", "MaxymumMcp", "relay", "relay.log");

            var log = new RelayLog(logPath);
            var utf8 = new UTF8Encoding(false);
            var stdout = Console.OpenStandardOutput();
            var outGate = new object();

            // Raw UTF-8 bytes, because Console.Out uses the OEM code page on Windows and would mangle other text.
            void ToClient(string line)
            {
                var bytes = utf8.GetBytes(line + "\n");
                lock (outGate)
                {
                    stdout.Write(bytes, 0, bytes.Length);
                    stdout.Flush();
                }
            }

            var options = new RelayOptions
            {
                ProjectRoot = project,
                InitializeCachePath = RelayEndpoint.InitializeCachePath(project),
            };
            var relay = new McpRelay(options, new RelayHttp(),
                McpRelay.FileProbe(project), ToClient, log.Write);
            log.Write("relay " + McpRelay.Version + " started for " + project + " (pid " +
                      System.Diagnostics.Process.GetCurrentProcess().Id + ")");

            try
            {
                using (var reader = new StreamReader(Console.OpenStandardInput(), utf8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null) relay.HandleClientLine(line);
                }
            }
            catch (Exception ex)
            {
                log.Write("reading from the client failed: " + ex);
            }

            log.Write("the client closed the connection; stopping");
            relay.Shutdown();
            // Stdout is closed first, so nothing Mono prints while it shuts down threads reaches the client.
            lock (outGate)
            {
                try { stdout.Flush(); stdout.Close(); } catch { }
            }
            return 0;
        }
    }

    /// <summary>Writes one small log file per project, shared by every relay the clients start and kept under a megabyte.</summary>
    internal sealed class RelayLog
    {
        private const long MaxBytes = 1024 * 1024;
        private readonly string _path;
        private readonly object _gate = new object();
        private readonly int _pid = System.Diagnostics.Process.GetCurrentProcess().Id;

        public RelayLog(string path)
        {
            _path = path;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes) File.WriteAllText(path, "");
            }
            catch { }
        }

        public void Write(string message)
        {
            var line = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + " [" + _pid + "] " + message;
            lock (_gate)
            {
                try
                {
                    using (var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                        w.WriteLine(line);
                }
                catch { }
                try { Console.Error.WriteLine(line); } catch { }
            }
        }
    }
}
