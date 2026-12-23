using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace Phi.Cli
{
    /// <summary>
    /// Drives a test program's keyboard and mouse through the QEMU monitor.
    /// One command per line in NAME.input:
    ///
    ///   expect TEXT       wait until the serial output contains TEXT (up to 10 s)
    ///   expect next TEXT  the same, but only in the output after what the last expect saw, so
    ///                     a scenario that logs in twice waits for the second login
    ///   wait MS           pause
    ///   type TEXT         press the keys for TEXT, one at a time
    ///   pixel X Y RRGGBB  check the color on the screen at (X, Y), in hex
    ///   screenshot NAME   save the screen as NAME.png in the test's build folder
    ///   mouse_to X Y      move the mouse pointer to (X, Y) on the screen
    ///   click X Y         move there and click the left button
    ///   dclick X Y        move there and double-click
    ///   drag X1 Y1 X2 Y2  press the left button at (X1, Y1), move to (X2, Y2) and let go
    ///   reboot            restart the machine on the same disk, so what the kernel saved is
    ///                     still there (the serial output carries on from before)
    ///   tls PORT HOST ROOT TEXT
    ///                     connect to the guest's TCP PORT with the host's own TLS 1.3 client,
    ///                     check its certificate is for HOST and goes back to ROOT (a root
    ///                     certificate's DER in hex), send TEXT and a newline, and expect them
    ///                     back (QEMU forwards the port from the start)
    ///   anything else     sent to the QEMU monitor as-is, e.g. sendkey ret, mouse_move 10 -5,
    ///                     mouse_button 1
    ///
    /// QEMU only moves the mouse by amounts, so the first of mouse_to, click, dclick and drag
    /// first pushes the pointer into the top left corner, where a driver stops it at (0, 0)
    /// (lib/phi/drivers/input.phi does); after that the script keeps track of where it is.
    ///
    /// Lines starting with # are comments.
    /// </summary>
    public static class InputScript
    {
        static readonly TimeSpan ExpectTimeout = TimeSpan.FromSeconds(10);

        /// <summary>A line that restarts the machine, which QEMU has to be started ready for.</summary>
        public static bool IsReboot(string line) => line.Trim() == "reboot";

        /// <summary>The most a single mouse_move goes along each axis; QEMU sends this much at once.</summary>
        const int MouseStep = 200;

        static readonly Dictionary<char, string> KeyNames = new()
        {
            [' '] = "spc", ['.'] = "dot", [','] = "comma", ['-'] = "minus", ['='] = "equal",
            ['/'] = "slash", [';'] = "semicolon", ['\''] = "apostrophe", ['['] = "bracket_left",
            [']'] = "bracket_right", ['\\'] = "backslash", ['`'] = "grave_accent",
            // symbols typed with Shift (on a US keyboard)
            [':'] = "shift-semicolon", ['?'] = "shift-slash", ['_'] = "shift-minus", ['+'] = "shift-equal",
            ['!'] = "shift-1", ['@'] = "shift-2", ['#'] = "shift-3", ['$'] = "shift-4", ['%'] = "shift-5",
            ['^'] = "shift-6", ['&'] = "shift-7", ['*'] = "shift-8", ['('] = "shift-9", [')'] = "shift-0",
            ['"'] = "shift-apostrophe", ['<'] = "shift-comma", ['>'] = "shift-dot", ['~'] = "shift-grave_accent",
            ['{'] = "shift-bracket_left", ['}'] = "shift-bracket_right", ['|'] = "shift-backslash",
        };

        /// <summary>
        /// Where an expect finds text in the output: the first time it shows up after seen (where
        /// the last expect's text ended), or for a plain expect anywhere; -1 if it isn't there yet.
        /// </summary>
        public static int FindExpected(string output, string text, bool next, int seen)
        {
            int found = output.IndexOf(text, Math.Min(seen, output.Length), StringComparison.Ordinal);
            if (found < 0 && !next) found = output.IndexOf(text, StringComparison.Ordinal);
            return found;
        }

        /// <summary>The guest port a tls line connects to (QEMU forwards it from the start), or null.</summary>
        public static int? TlsPort(string line)
        {
            string[] words = line.Trim().Split(' ', 3);
            return words.Length >= 2 && words[0] == "tls" && int.TryParse(words[1], out int port) ? port : null;
        }

        /// <summary>
        /// tls PORT HOST ROOT TEXT: .NET's TLS 1.3 client (the host's own, Windows' SChannel on
        /// Windows) connects to the guest's PORT, checks its certificate is for HOST and goes back
        /// to ROOT (a root certificate's DER, in hex), sends TEXT and a newline, and expects them
        /// back. null when it all worked, otherwise what didn't.
        /// </summary>
        static string? TlsEcho(string rest, IReadOnlyDictionary<int, int>? forwards, CancellationToken cancel)
        {
            string[] parts = rest.Split(' ', 4);
            if (parts.Length != 4 || !int.TryParse(parts[0], out int guestPort))
                return "expected 'tls PORT HOST ROOT TEXT'";
            if (forwards == null || !forwards.TryGetValue(guestPort, out int hostPort))
                return $"port {guestPort} isn't forwarded";
            string host = parts[1], text = parts[3];
            using var root = new System.Security.Cryptography.X509Certificates.X509Certificate2(Convert.FromHexString(parts[2]));

            using var tcp = new TcpClient();
            tcp.Connect("127.0.0.1", hostPort);
            tcp.ReceiveTimeout = tcp.SendTimeout = 10000;
            string? why = null;
            using var tls = new System.Net.Security.SslStream(tcp.GetStream(), false, (_, certificate, chain, errors) =>
            {
                // its chain checked against ROOT alone, with the certificates it sent
                if (certificate == null) { why = "the server showed no certificate"; return false; }
                if ((errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) != 0) { why = $"the certificate isn't for {host}"; return false; }
                using var check = new System.Security.Cryptography.X509Certificates.X509Chain();
                check.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
                check.ChainPolicy.CustomTrustStore.Add(root);
                check.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
                if (chain != null) check.ChainPolicy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore);
                bool good = check.Build(new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate));
                if (!good) why = "the chain doesn't go back to the root: " + string.Join(", ", check.ChainStatus.Select(s => s.StatusInformation.Trim()));
                return good;
            });
            try
            {
                tls.AuthenticateAsClient(new System.Net.Security.SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls13,
                });
            }
            catch (Exception e) { return why ?? $"the handshake failed: {e.Message}"; }

            byte[] line = Encoding.UTF8.GetBytes(text + "\n");
            tls.Write(line);
            tls.Flush();
            var back = new List<byte>();
            var one = new byte[1];
            try
            {
                while (back.Count < line.Length && tls.Read(one, 0, 1) == 1) back.Add(one[0]);
            }
            catch (IOException e) { return $"reading the answer: {e.Message}"; }
            string answer = Encoding.UTF8.GetString(back.ToArray());
            if (answer != text + "\n") return $"sent \"{text}\" and got \"{answer.TrimEnd()}\" back";
            tls.ShutdownAsync().Wait(2000);
            return null;
        }

        /// <returns>null when every line ran, otherwise what went wrong</returns>
        public static string? Run(int port, IReadOnlyList<string> lines, Func<string> serial, CancellationToken cancel,
                                  string? folder = null, IReadOnlyDictionary<int, int>? forwards = null)
        {
            folder ??= Path.GetTempPath();
            Screenshot? screen = null; // consecutive pixel checks share one screendump
            using TcpClient client = Connect(port, cancel);
            NetworkStream stream = client.GetStream();

            // the monitor talks back (banner, prompts, echo); read it so it never blocks
            _ = Task.Run(() =>
            {
                var buffer = new byte[1024];
                try { while (stream.Read(buffer, 0, buffer.Length) > 0) { } } catch { }
            });

            // the machine can end at any point in a line, if that line is what made it end: a click
            // that shuts it down has nothing to let go of, and the line is as done as it gets
            bool ended = false;
            void Send(string command)
            {
                if (ended) return;
                byte[] bytes = Encoding.ASCII.GetBytes(command + "\n");
                try { stream.Write(bytes, 0, bytes.Length); }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    ended = true;
                    return;
                }
                Delay(150, cancel); // sendkey holds a key for 100 ms
            }

            // where the pointer is, once a mouse_to (or click, ...) has put it in the corner
            int? mouseX = null, mouseY = null;
            void MoveTo(int x, int y)
            {
                if (mouseX == null)
                {
                    // in steps: QEMU holds on to a move bigger than it can send at once, and would
                    // take what's left of it off the moves that come next
                    for (int i = 0; i < 10; i++) Send("mouse_move -250 -250");
                    Delay(200, cancel);
                    mouseX = mouseY = 0;
                }
                // a big move in steps, for the same reason: otherwise a click right after it can be
                // pressed while the pointer is still on its way
                int dx = x - mouseX.Value, dy = y - mouseY!.Value;
                do
                {
                    int stepX = Math.Clamp(dx, -MouseStep, MouseStep), stepY = Math.Clamp(dy, -MouseStep, MouseStep);
                    Send($"mouse_move {stepX} {stepY}");
                    dx -= stepX;
                    dy -= stepY;
                } while (dx != 0 || dy != 0);
                mouseX = x;
                mouseY = y;
                Delay(60, cancel);
            }

            // the line being run, so a script cut short can say where it was
            int lineNumber = 0;
            string? running = null;
            string Stopped() => running == null
                ? "the input script hadn't started"
                : $"the input script was at line {lineNumber}: {running}";

            // where the text the last expect saw ends, for expect next
            int seen = 0;

            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                // (a line that hasn't run, so what happened is the program stopping before it)
                if (ended || cancel.IsCancellationRequested) return $"the input script hadn't got to line {i + 1}: {line}";
                lineNumber = i + 1;
                running = line;

                string word = line.Split(' ', 2)[0];
                string rest = line.Length > word.Length ? line[(word.Length + 1)..] : "";
                if (word != "pixel") screen = null;

                switch (word)
                {
                    case "expect":
                    {
                        bool next = rest.StartsWith("next ");
                        string text = next ? rest[5..] : rest;
                        var clock = Stopwatch.StartNew();
                        int found;
                        while ((found = FindExpected(serial(), text, next, seen)) < 0)
                        {
                            if (clock.Elapsed > ExpectTimeout)
                                return $"input script: never saw \"{text}\"" + (next ? " after what the last expect saw" : "");
                            if (cancel.IsCancellationRequested) return Stopped();
                            Thread.Sleep(20);
                        }
                        seen = Math.Max(seen, found + text.Length);
                        // the rest of its line first: what comes next may restart the machine in the middle
                        // of it. A prompt never ends its line, so not for long.
                        clock.Restart();
                        while (clock.ElapsedMilliseconds < 50 && !cancel.IsCancellationRequested
                               && serial().IndexOf('\n', found + text.Length) < 0) Thread.Sleep(5);
                        break;
                    }

                    case "wait":
                        Delay(int.Parse(rest), cancel);
                        break;

                    case "tls":
                    {
                        string? failed = TlsEcho(rest, forwards, cancel);
                        if (failed != null) return $"input script: tls: {failed}";
                        break;
                    }

                    case "reboot":
                        Send("system_reset");
                        mouseX = mouseY = null;   // the mouse driver starts again in the middle
                        break;

                    case "type":
                        foreach (char c in rest) Send("sendkey " + KeyName(c));
                        break;

                    case "pixel":
                    {
                        string[] parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length != 3 || !int.TryParse(parts[0], out int x) || !int.TryParse(parts[1], out int y)
                            || !int.TryParse(parts[2], System.Globalization.NumberStyles.HexNumber, null, out int wanted))
                            return $"input script: expected 'pixel X Y RRGGBB' but found \"{line}\"";

                        screen ??= Capture(Send, Path.Combine(folder, "pixel-check.ppm"), cancel);
                        if (screen == null) return "input script: QEMU didn't save the screen";
                        if (x < 0 || y < 0 || x >= screen.Width || y >= screen.Height)
                            return $"input script: ({x}, {y}) is off the {screen.Width}x{screen.Height} screen";

                        int got = screen.Pixel(x, y);
                        if (got != wanted) return $"input script: the pixel at ({x}, {y}) is {got:X6}, not {wanted:X6}";
                        break;
                    }

                    case "screenshot":
                    {
                        Screenshot? shot = Capture(Send, Path.Combine(folder, rest + ".ppm"), cancel);
                        if (shot == null) return "input script: QEMU didn't save the screen";
                        shot.SavePng(Path.Combine(folder, rest + ".png"));
                        break;
                    }

                    case "mouse_to" or "click" or "dclick" or "drag":
                    {
                        int count = word == "drag" ? 4 : 2;
                        var numbers = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => int.TryParse(p, out int n) && n >= 0 ? n : -1).ToList();
                        if (numbers.Count != count || numbers.Contains(-1))
                            return $"input script: expected '{word} {(count == 4 ? "X1 Y1 X2 Y2" : "X Y")}' but found \"{line}\"";

                        MoveTo(numbers[0], numbers[1]);
                        switch (word)
                        {
                            case "click":
                                Send("mouse_button 1");
                                Send("mouse_button 0");
                                Delay(100, cancel);
                                break;
                            case "dclick":
                                Send("mouse_button 1");
                                Send("mouse_button 0");
                                Send("mouse_button 1");
                                Send("mouse_button 0");
                                Delay(100, cancel);
                                break;
                            case "drag":
                                Send("mouse_button 1");
                                MoveTo(numbers[2], numbers[3]);
                                Send("mouse_button 0");
                                Delay(100, cancel);
                                break;
                        }
                        break;
                    }

                    default:
                        // a relative move written in the script keeps the position known
                        string[] move = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (mouseX != null && move.Length >= 3 && move[0] == "mouse_move"
                            && int.TryParse(move[1], out int dx) && int.TryParse(move[2], out int dy))
                        {
                            mouseX = Math.Max(0, mouseX.Value + dx);
                            mouseY = Math.Max(0, mouseY!.Value + dy);
                        }
                        Send(line);
                        break;
                }
            }

            return null;
        }

        /// <summary>Has QEMU save the screen as a PPM file, and reads it once it's complete.</summary>
        static Screenshot? Capture(Action<string> send, string ppm, CancellationToken cancel)
        {
            if (File.Exists(ppm)) File.Delete(ppm);
            send("screendump " + Path.GetFullPath(ppm).Replace('\\', '/'));

            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(5) && !cancel.IsCancellationRequested)
            {
                try
                {
                    if (File.Exists(ppm) && Screenshot.ReadPpm(File.ReadAllBytes(ppm)) is Screenshot shot)
                    {
                        File.Delete(ppm);
                        return shot;
                    }
                }
                catch (IOException) { } // still being written
                Thread.Sleep(50);
            }
            return null;
        }

        static string KeyName(char c)
        {
            if (KeyNames.TryGetValue(c, out string? name)) return name;
            if (char.IsUpper(c)) return "shift-" + char.ToLower(c);
            return c.ToString();
        }

        /// <summary>Connects to a QEMU monitor, waiting up to 5 seconds for QEMU to start listening.</summary>
        internal static TcpClient Connect(int port, CancellationToken cancel)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return new TcpClient("127.0.0.1", port);
                }
                catch (SocketException) when (clock.Elapsed < TimeSpan.FromSeconds(5) && !cancel.IsCancellationRequested)
                {
                    Thread.Sleep(50);
                }
            }
        }

        static void Delay(int ms, CancellationToken cancel) => cancel.WaitHandle.WaitOne(ms);
    }
}
