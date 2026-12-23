using System.Text;

namespace Phi.Cli
{
    /// <summary>
    /// phi fuzz parsers: PHI's own code that reads what others send, given what others could send.
    /// Each program holds inputs made from real ones (ParserSeeds: a TLS 1.3 handshake's messages
    /// and records and its certificates; DNS answers and HTTP replies made here) with a few things
    /// changed: a length made 0, one less or one more than what follows, or as large as it can be;
    /// a byte or a bit changed; the input cut short, a piece taken out, a piece repeated. Lengths
    /// are found as each format has them (DER's, TLS's, DNS's, HTTP's numbers and lines), so most
    /// changes are where a parser has to check.
    ///
    /// Each input is copied into a block of its own that it ends, on the checking heap
    /// (samples/own_heap), whose next page can't be touched: a parser that reads one byte past
    /// what it was given, or writes past a block, stops the program at that line. Nothing is
    /// known of what a parser should make of an input it hasn't seen, so the program prints
    /// only which input it is on: one that stops, or never ends, is the one before the line
    /// that's missing.
    ///
    /// What's read: DnsMessage.Answer (net.dnsmessage); X509.Parse, MatchesHost, CheckSignature
    /// (so Rsa and the curves with a changed key) and Chain (crypto.x509, crypto.der); a TLS 1.3
    /// client and server given each handshake message (Tls13.HandleMessage) and whole records
    /// (Tls13.Received); and net.web's replies, from a server on a thread over 127.0.0.1, read
    /// into a block the size Read is given.
    ///
    /// Not here, as they're in a kernel: net.dhcp and net.tcp's options (the test
    /// kernel32_net_options), and fs.fat16, whose disks are fuzzed by the tests
    /// kernel32_fat_fuzz and kernel32_fat32_fuzz.
    /// </summary>
    public static class ParserFuzzer
    {
        const int DnsCases = 24, CertCases = 12, TlsCases = 24, HttpCases = 12;

        public static CodeFuzzer.Case? Make(int seed) => new Maker(new Random(seed), seed).Program();

        sealed class Maker
        {
            readonly Random rng;
            readonly int seed;
            readonly StringBuilder main = new();
            readonly StringBuilder expected = new();

            public Maker(Random rng, int seed) { this.rng = rng; this.seed = seed; }

            public CodeFuzzer.Case Program()
            {
                for (int n = 0; n < DnsCases; n++) Dns(n);
                for (int n = 0; n < CertCases; n++) Cert(n);
                for (int n = 0; n < TlsCases; n++) Tls(n);
                for (int n = 0; n < HttpCases; n++) Http(n);
                expected.Append("end\n");
                string source = Template
                    .Replace("@SEED@", seed.ToString())
                    .Replace("@ROOT@", ParserSeeds.Root).Replace("@MIDDLE@", ParserSeeds.Middle)
                    .Replace("@LEAF@", ParserSeeds.Leaf).Replace("@KEY@", ParserSeeds.Key)
                    .Replace("@CH@", ParserSeeds.ClientHello).Replace("@EE@", ParserSeeds.EncryptedExtensions)
                    .Replace("@CERT@", ParserSeeds.Certificate).Replace("@CV@", ParserSeeds.CertificateVerify)
                    .Replace("@CASES@", main.ToString());
                return new CodeFuzzer.Case(source, expected.ToString(), CheckedHeap: true, OnlyChecked: true);
            }

            void Emit(string label, string call)
            {
                main.Append($"\tlog '{label}\\n';\n\t{call}\n");
                expected.Append(label).Append('\n');
            }

            static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
            static byte[] Bytes(string hex) => Convert.FromHexString(hex);

            // ============================================================ DNS

            void Dns(int n)
            {
                var (message, fields) = DnsAnswer();
                byte[] changed = Mutate(message, fields, Changes());
                Emit($"dns {n}", $"call Dns: '{Hex(changed)}' {changed.Length};");
            }

            /// <summary>An answer to question 0x1234 for an A record: some CNAMEs, then addresses, names compressed or not.</summary>
            (byte[], List<Field>) DnsAnswer()
            {
                var b = new List<byte>();
                var fields = new List<Field>();
                void U16(int v) { b.Add((byte)(v >> 8)); b.Add((byte)v); }
                void Count(int v) { fields.Add(new Field(b.Count, 2)); U16(v); }
                void Name(string name)
                {
                    foreach (string part in name.Split('.'))
                    {
                        fields.Add(new Field(b.Count, 1));
                        b.Add((byte)part.Length);
                        b.AddRange(Encoding.ASCII.GetBytes(part));
                    }
                    fields.Add(new Field(b.Count, 1));
                    b.Add(0);
                }
                int questions = rng.Next(4) == 0 ? 2 : 1;
                int cnames = rng.Next(3), addresses = rng.Next(1, 4);
                U16(0x1234); U16(0x8180);
                Count(questions); Count(cnames + addresses); Count(0); Count(0);
                for (int q = 0; q < questions; q++) { Name(q == 0 ? "www.phi.test" : "other.phi.test"); U16(1); U16(1); }
                for (int a = 0; a < cnames + addresses; a++)
                {
                    if (rng.Next(2) == 0) { fields.Add(new Field(b.Count, 2)); U16(0xC00C); }
                    else Name("www.phi.test");
                    bool cname = a < cnames;
                    U16(cname ? 5 : 1); U16(1);
                    U16(0); U16(60 + rng.Next(3600));
                    if (cname)
                    {
                        int at = b.Count;
                        fields.Add(new Field(at, 2));
                        U16(0);
                        int start = b.Count;
                        Name($"host{a}.phi.test");
                        int size = b.Count - start;
                        b[at] = (byte)(size >> 8); b[at + 1] = (byte)size;
                    }
                    else
                    {
                        fields.Add(new Field(b.Count, 2));
                        U16(4);
                        b.AddRange(new byte[] { 10, 0, 2, (byte)(a + 1) });
                    }
                }
                return (b.ToArray(), fields);
            }

            // ============================================================ certificates

            void Cert(int n)
            {
                string which = (n % 3) switch { 0 => "root", 1 => "middle", _ => "leaf" };
                byte[] der = Bytes(which switch { "root" => ParserSeeds.Root, "middle" => ParserSeeds.Middle, _ => ParserSeeds.Leaf });
                var fields = new List<Field>();
                DerFields(der, 0, der.Length, fields, 0);
                byte[] changed = Mutate(der, fields, Changes());
                Emit($"certificate {n} ({which})", $"call Cert: '{Hex(changed)}' {changed.Length};");
            }

            /// <summary>Each DER length in der[start..end), and inside what's made of other elements (and BIT and OCTET STRINGs that hold some).</summary>
            static void DerFields(byte[] der, int start, int end, List<Field> fields, int depth)
            {
                int pos = start;
                while (pos + 2 <= end && depth < 12)
                {
                    int tag = der[pos];
                    int lengthAt = pos + 1;
                    int first = der[lengthAt];
                    int length, header;
                    if (first < 0x80) { length = first; header = 2; fields.Add(new Field(lengthAt, 1)); }
                    else
                    {
                        int k = first & 0x7F;
                        if (k < 1 || k > 3 || lengthAt + 1 + k > end) return;
                        length = 0;
                        for (int i = 0; i < k; i++) length = (length << 8) | der[lengthAt + 1 + i];
                        header = 2 + k;
                        fields.Add(new Field(lengthAt, 1));                 // how many bytes of length
                        fields.Add(new Field(lengthAt + 1, k));             // and the length
                    }
                    int inside = pos + header;
                    if (inside + length > end) return;
                    if ((tag & 0x20) != 0) DerFields(der, inside, inside + length, fields, depth + 1);
                    else if (tag == 0x03 && length > 1 && inside + 1 < end && der[inside + 1] == 0x30) DerFields(der, inside + 1, inside + length, fields, depth + 1);
                    else if (tag == 0x04 && length > 0 && der[inside] == 0x30) DerFields(der, inside, inside + length, fields, depth + 1);
                    pos = inside + length;
                }
            }

            // ============================================================ TLS 1.3

            static readonly string[] TlsKinds =
            {
                "a ClientHello, to a server", "a ServerHello, to a client", "EncryptedExtensions, to a client",
                "a Certificate, to a client", "a CertificateVerify, to a client", "the server Finished, to a client",
                "the client Finished, to a server", "records, to a client", "records, to a server",
            };

            void Tls(int n)
            {
                int kind = n % TlsKinds.Length;
                byte[] input; var fields = new List<Field>();
                switch (kind)
                {
                    case 0: input = Bytes(ParserSeeds.ClientHello); HelloFields(input, 4, input.Length, fields, client: true); break;
                    case 1: input = Bytes(ParserSeeds.ServerHello); HelloFields(input, 4, input.Length, fields, client: false); break;
                    case 2: input = Bytes(ParserSeeds.EncryptedExtensions); fields.Add(new Field(4, 2)); ExtensionFields(input, 6, input.Length, fields); break;
                    case 3: input = Bytes(ParserSeeds.Certificate); CertificateFields(input, fields); break;
                    case 4: input = Bytes(ParserSeeds.CertificateVerify); fields.Add(new Field(6, 2)); DerFields(input, 8, input.Length, fields, 0); break;
                    case 5: input = Bytes(ParserSeeds.ServerFinished); break;
                    case 6: input = Bytes(ParserSeeds.ClientFinished); break;
                    case 7: input = Bytes(ParserSeeds.ServerFlight); RecordFields(input, fields, hello: false); break;
                    default: input = Bytes(ParserSeeds.ClientHelloRecord); RecordFields(input, fields, hello: true); break;
                }
                if (kind <= 6) fields.Add(new Field(1, 3));               // the message's own length
                byte[] changed = Mutate(input, fields, Changes());
                // Tls13.HandleMessage is given whole messages, of 4 bytes or more (AddMessages sees to it)
                if (kind <= 6 && changed.Length < 4) changed = changed.Concat(new byte[4 - changed.Length]).ToArray();
                if (changed.Length > 32768) changed = changed.Take(32768).ToArray();
                Emit($"tls {n}: {TlsKinds[kind]}", $"call Tls: {kind} '{Hex(changed)}' {changed.Length};");
            }

            static int U16(byte[] b, int at) => at + 1 < b.Length ? (b[at] << 8) | b[at + 1] : 0;
            static int U24(byte[] b, int at) => at + 2 < b.Length ? (b[at] << 16) | (b[at + 1] << 8) | b[at + 2] : 0;

            /// <summary>A ClientHello's or ServerHello's lengths, from body (after the message's header).</summary>
            static void HelloFields(byte[] m, int body, int end, List<Field> fields, bool client)
            {
                int pos = body + 34;                                          // version and random
                if (pos >= end) return;
                fields.Add(new Field(pos, 1)); pos += 1 + m[pos];            // session id
                if (client)
                {
                    if (pos + 2 > end) return;
                    fields.Add(new Field(pos, 2)); pos += 2 + U16(m, pos);    // suites
                    if (pos + 1 > end) return;
                    fields.Add(new Field(pos, 1)); pos += 1 + m[pos];        // compression
                }
                else pos += 3;                                               // the suite, and compression
                if (pos + 2 > end) return;
                fields.Add(new Field(pos, 2));
                ExtensionFields(m, pos + 2, Math.Min(end, pos + 2 + U16(m, pos)), fields);
            }

            /// <summary>Extensions' lengths, and the lists inside those PHI reads (SNI, groups, signatures, ALPN, versions, key shares).</summary>
            static void ExtensionFields(byte[] m, int pos, int end, List<Field> fields)
            {
                while (pos + 4 <= end)
                {
                    int type = U16(m, pos), size = U16(m, pos + 2);
                    fields.Add(new Field(pos, 2));
                    fields.Add(new Field(pos + 2, 2));
                    int inside = pos + 4;
                    if (inside + size > end) return;
                    switch (type)
                    {
                        case 0 when size >= 5: fields.Add(new Field(inside, 2)); fields.Add(new Field(inside + 3, 2)); break;   // SNI
                        case 10 or 13 or 16 when size >= 2:
                            fields.Add(new Field(inside, 2));
                            if (type == 16) for (int p = inside + 2; p < inside + size; p += 1 + m[p]) fields.Add(new Field(p, 1));
                            break;
                        case 43 when size >= 1 && size != 2: fields.Add(new Field(inside, 1)); break;                         // versions a client offers
                        case 51 when size >= 2:                                                                               // key shares
                        {
                            int p = inside;
                            if (size != 36) { fields.Add(new Field(p, 2)); p += 2; }                                       // a client's list
                            while (p + 4 <= inside + size) { fields.Add(new Field(p + 2, 2)); p += 4 + U16(m, p + 2); }
                            break;
                        }
                    }
                    pos = inside + size;
                }
            }

            static void CertificateFields(byte[] m, List<Field> fields)
            {
                fields.Add(new Field(4, 1));                                 // request context
                int pos = 5 + m[4];
                fields.Add(new Field(pos, 3));
                int end = Math.Min(m.Length, pos + 3 + U24(m, pos));
                pos += 3;
                while (pos + 3 <= end)
                {
                    int length = U24(m, pos);
                    fields.Add(new Field(pos, 3));
                    if (pos + 3 + length + 2 > end) return;
                    DerFields(m, pos + 3, pos + 3 + length, fields, 0);
                    pos += 3 + length;
                    fields.Add(new Field(pos, 2));
                    pos += 2 + U16(m, pos);
                }
            }

            static void RecordFields(byte[] m, List<Field> fields, bool hello)
            {
                int pos = 0;
                while (pos + 5 <= m.Length)
                {
                    fields.Add(new Field(pos, 1));                           // its type
                    fields.Add(new Field(pos + 3, 2));
                    int length = U16(m, pos + 3);
                    if (m[pos] == 22 && pos + 5 + 4 <= m.Length)
                    {
                        fields.Add(new Field(pos + 6, 3));
                        if (hello) HelloFields(m, pos + 9, Math.Min(m.Length, pos + 5 + length), fields, client: m[pos + 5] == 1);
                    }
                    pos += 5 + length;
                }
            }

            // ============================================================ HTTP

            static readonly string[] Numbers =
            {
                "0", "1", "-1", "-0", "+5", "4294967295", "4294967296", "2147483648", "9223372036854775807",
                "9223372036854775808", "18446744073709551615", "18446744073709551616", "99999999999999999999999",
                "999999999999999999", "1000000000000000000", "", " ", "1 2", "1x", "0x10", "00000000000000000000001",
            };
            static readonly string[] Huge =
            {
                "9223372036854775807", "9223372036854775808", "18446744073709551615", "18446744073709551616",
                "99999999999999999999999", "4294967296", "4294967295", "2147483648", "999999999999999999",
            };
            static readonly string[] ChunkSizes =
            {
                "0", "1", "ffffffffffffffff", "10000000000000000", "fffffffffffffffff", "7fffffffffffffff", "8000000000000000",
                "", "-1", "g", "1;x=y", "5 ", " 5", "FFFFFFFF", "100000000", "0000000000000000005",
            };

            void Http(int n)
            {
                // (a quarter of them longer than the 4096 bytes Read is given at a time)
                string body = "hello, world: " + new string('x', rng.Next(4) == 0 ? rng.Next(4000, 30000) : rng.Next(0, 3000));
                var lines = new List<string> { "HTTP/1.1 200 OK", "Content-Type: text/plain" };
                string rest;
                switch (rng.Next(4))
                {
                    case 0:
                        lines.Add("Content-Length: " + body.Length);
                        rest = body;
                        break;
                    case 1:
                    {
                        lines.Add("Transfer-Encoding: chunked");
                        var chunks = new StringBuilder();
                        int at = 0;
                        while (at < body.Length)
                        {
                            int size = Math.Min(body.Length - at, rng.Next(1, 700));
                            chunks.Append($"{size:x}\r\n{body.Substring(at, size)}\r\n");
                            at += size;
                        }
                        chunks.Append(rng.Next(2) == 0 ? "0\r\n\r\n" : "0\r\nX-Trailer: 1\r\n\r\n");
                        rest = chunks.ToString();
                        break;
                    }
                    case 2:
                        lines.Add("Connection: close");
                        rest = body;
                        break;
                    default:
                        lines[0] = rng.Next(2) == 0 ? "HTTP/1.1 302 Found" : "HTTP/1.1 301 Moved Permanently";
                        lines.Add(rng.Next(2) == 0 ? "Location: /again" : "Location: again?x=1");
                        lines.Add("Content-Length: 0");
                        rest = "";
                        break;
                }
                int changes = Changes();
                for (int c = 0; c < changes; c++)
                {
                    switch (rng.Next(9) is int pick && pick >= 7 ? pick - 7 : pick)
                    {
                        case 0:     // a number in a header: most often the length
                        {
                            int i = lines.FindIndex(l => l.StartsWith("Content-Length", StringComparison.Ordinal));
                            if (i < 0 || rng.Next(4) == 0) i = rng.Next(lines.Count);
                            int colon = lines[i].IndexOf(": ", StringComparison.Ordinal);
                            if (colon > 0 && lines[i].StartsWith("Content-Length", StringComparison.Ordinal) && rng.Next(3) != 0)
                            {
                                // past what a number holds half the time, and near the real length the rest
                                long real = rest.Length;
                                string[] near = { (real + 1).ToString(), (real - 1).ToString(), (real * 2).ToString(), "0", (real + 100000).ToString() };
                                lines[i] = "Content-Length: " + (rng.Next(2) == 0 ? Huge[rng.Next(Huge.Length)] : near[rng.Next(near.Length)]);
                            }
                            else if (colon > 0) lines[i] = lines[i].Substring(0, colon + 2) + Numbers[rng.Next(Numbers.Length)];
                            else lines[i] = "HTTP/1.1 " + Numbers[rng.Next(Numbers.Length)] + " X";
                            break;
                        }
                        case 1:     // a chunk's size
                            if (rest.Contains("\r\n"))
                            {
                                int end = rest.IndexOf("\r\n", StringComparison.Ordinal);
                                if (rng.Next(2) == 0 || end > 20) rest = ChunkSizes[rng.Next(ChunkSizes.Length)] + rest.Substring(Math.Min(end, rest.Length));
                                else rest = ChunkSizes[rng.Next(ChunkSizes.Length)] + rest.Substring(end);
                            }
                            else lines.Add("Transfer-Encoding: chunked");
                            break;
                        case 2:     // a header twice, or a long one
                            if (rng.Next(2) == 0) lines.Insert(1 + rng.Next(lines.Count - 1), lines[rng.Next(1, lines.Count)]);
                            else lines.Insert(1, "X-Long: " + new string('a', rng.Next(1000, 20000)));
                            break;
                        case 3:     // a line without its \r, or without its colon
                        {
                            int i = rng.Next(lines.Count);
                            lines[i] = rng.Next(2) == 0 ? lines[i] + "\n" + lines[i] : lines[i].Replace(": ", " ");
                            break;
                        }
                        case 4:     // many headers
                            for (int k = rng.Next(20, 300); k > 0; k--) lines.Insert(1, "X-" + k + ": " + k);
                            break;
                        case 5:     // the status line
                            lines[0] = new[] { "HTTP/1.1", "HTTP/1.1 ", "HTTP/1.0 200", "HTTP/9 200 OK", "200 OK", "", "HTTP/1.1 2000000000000 OK", "HTTP/1.1 -200 OK" }[rng.Next(8)];
                            break;
                        default:    // bytes, at the end
                            break;
                    }
                }
                byte[] reply = Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n\r\n" + rest);
                if (rng.Next(3) == 0) reply = Mutate(reply, new List<Field>(), 1);
                if (reply.Length > 40000) reply = reply.Take(40000).ToArray();
                Emit($"http {n}", $"call Http: '{Hex(reply)}' {reply.Length};");
            }

            // ============================================================ changes

            /// <summary>How many changes to make: one, half the time, as more often leaves nothing a parser gets far into.</summary>
            int Changes() => rng.Next(10) switch { < 5 => 1, < 8 => 2, _ => 3 };

            readonly record struct Field(int At, int Width);

            /// <summary>input with count changes, most of them to its fields (lengths and counts).</summary>
            byte[] Mutate(byte[] input, List<Field> fields, int count)
            {
                var b = new List<byte>(input);
                for (int c = 0; c < count; c++)
                {
                    int choice = rng.Next(10);
                    if (fields.Count > 0 && choice < 5)
                    {
                        Field f = fields[rng.Next(fields.Count)];
                        if (f.At + f.Width > b.Count) continue;
                        long now = 0;
                        for (int i = 0; i < f.Width; i++) now = (now << 8) | b[f.At + i];
                        long most = (1L << (8 * f.Width)) - 1;
                        long after = b.Count - f.At - f.Width;
                        long[] values = { 0, 1, most, most - 1, most / 2, most / 2 + 1, now + 1, now - 1, now + 2, now * 2,
                                          after, after + 1, after - 1, now + rng.Next(1, 300), 0x80, 0x7F, 0x81, 0x84, 0xFF };
                        long v = values[rng.Next(values.Length)] & most;
                        for (int i = f.Width - 1; i >= 0; i--) { b[f.At + i] = (byte)v; v >>= 8; }
                        continue;
                    }
                    if (b.Count == 0) { b.Add((byte)rng.Next(256)); continue; }
                    int at = rng.Next(b.Count);
                    switch (choice)
                    {
                        case 5: b[at] ^= (byte)(1 << rng.Next(8)); break;
                        case 6: b[at] = new byte[] { 0, 1, 0x7F, 0x80, 0xFF, 0xC0, 0x3F }[rng.Next(7)]; break;
                        case 7:     // cut short: often near the end, where a last length points past it
                            {
                                int keep = rng.Next(2) == 0 ? at : Math.Max(0, b.Count - rng.Next(1, 8));
                                b.RemoveRange(keep, b.Count - keep);
                            }
                            break;
                        case 8:     // a piece taken out
                            b.RemoveRange(at, Math.Min(b.Count - at, rng.Next(1, 40)));
                            break;
                        default:    // a piece repeated, or bytes added
                        {
                            int length = Math.Min(b.Count - at, rng.Next(1, 64));
                            var piece = rng.Next(2) == 0 ? b.GetRange(at, length) : Enumerable.Range(0, length).Select(_ => (byte)rng.Next(256)).ToList();
                            b.InsertRange(rng.Next(b.Count + 1), piece);
                            break;
                        }
                    }
                }
                if (b.Count == 0) b.Add(0);
                return b.ToArray();
            }
        }

        const string Template = @"# made by phi fuzz parsers (seed @SEED@): each input below is a real one with a few things
# changed, read by PHI's own code on the checking heap (memory/, beside this file), in a block of
# its own that it ends. It prints which input it's on: one that stops it, or never ends, is the
# one before the line that's missing.
use net.sockets;
use net.web;
use net.tls13;
use net.dnsmessage;
use crypto.x509;
use user.threads;

phi.FuzzParsers:Program
{
	u8 root[843];
	u8 middle[632];
	u8 leaf[428];
	u8 key[121];
	u8 real_hello[189];
	u8 real_extensions[15];
	u8 real_certificate[1078];
	u8 real_verify[79];
	Certificate real_root;
	Certificate real_leaf;
	Certificate chain[2];                 # what's read, then the real intermediate
	TlsIdentity identity;
	TlsSession session;
	ptr<u8> loaded: 0;

	# the web server: the reply it gives every request
	u8 reply[40000];
	u32 reply_length: 0;
	u8 request[4096];
	int listener: -1;
	bln answering: false;
	bln stopping: false;
	str url: [100];

	call Bytes.FromHex: '@ROOT@' addr root 843;
	call Bytes.FromHex: '@MIDDLE@' addr middle 632;
	call Bytes.FromHex: '@LEAF@' addr leaf 428;
	call Bytes.FromHex: '@KEY@' addr key 121;
	call Bytes.FromHex: '@CH@' addr real_hello 189;
	call Bytes.FromHex: '@EE@' addr real_extensions 15;
	call Bytes.FromHex: '@CERT@' addr real_certificate 1078;
	call Bytes.FromHex: '@CV@' addr real_verify 79;
	X509.now is 1793923200;               # 2026-11-05: the certificates are from 2026-11-02
	call X509.Trust: addr root 843;
	bln ready: (X509.Parse: addr real_root addr root 843) and (X509.Parse: addr real_leaf addr leaf 428);
	ready is ready and (X509.Parse: addr chain:1 addr middle 632);
	ready is ready and (Tls13.Identity: addr identity addr leaf 428 addr key 121) and (Tls13.AddIssuer: addr identity addr middle 632);
	if not ready
		log 'the real inputs were not read: ' X509.error '\n';
	;;

	u32 port: 20000 + ((OS.CurrentTask) % 12000) as u32;
	while listener < 0
		listener is (Tcp.Listen: port);
		if listener >= 0 and not (Reached: port)
			call Tcp.StopListening: listener;
			listener is -1;
		;;
		if listener < 0
			port++;
		;;
	;;
	url is ('http://127.0.0.1:' port '/fuzz');
	Web.keep is false;
	Web.timeout is 3000;
	Dns.server is (Net.ParseIp: '127.0.0.1');   # (a name a reply sends it to is asked of nobody)
	Dns.server_port is 9;
	Dns.wait is 50;
	int thread: (Threads.Start: addr Serve 0);

@CASES@
	atomic stopping is true;
	call Threads.Wait: thread;
	call Tcp.StopListening: listener;
	log 'end\n';

	# whether a connection to port at 127.0.0.1 comes here: a program that listens at that address alone gets it instead,
	# though macOS and Windows let both of them listen
	[Reached: u32 port: 0; : bln]
		int c: (Tcp.Connect: (Net.ParseIp: '127.0.0.1') port);
		if c < 0 return false;
		int here: -1;
		int start: (OS.GetTicks);
		while here < 0 and (OS.GetTicks) - start < 1000
			here is (Tcp.Accept: listener);
			if here < 0
				call OS.Sleep: 1;
			;;
		;;
		call Tcp.Close: c 0;
		if here < 0 return false;
		call Tcp.Close: here 0;
	[end: true]

	# hex's n bytes, at the end of a block of their own: reading past them stops the program
	[Load: ptr<u8> hex: 0; u32 n: 0;]
		u32 room: (n + 7) & ~7;
		loaded is new u8[room];
		ptr<u8> data: loaded + (room - n);
		call Bytes.FromHex: hex data n;
	[end: data]

	[Unload]
		free loaded;
		loaded is 0;
	[end]

	[Dns: ptr<u8> hex: 0; u32 n: 0;]
		ptr<u8> data: (Load: hex n);
		u32 lasts: 0;
		call DnsMessage.Answer: data n 0x1234 addr lasts;
		call Unload;
	[end]

	# read as a certificate, then everything that looks at one: its host, its dates, its
	# signature, its key signing the real ones, and a chain to the root
	[Cert: ptr<u8> hex: 0; u32 n: 0;]
		ptr<u8> data: (Load: hex n);
		if (X509.Parse: addr chain:0 data n)
			call X509.MatchesHost: addr chain:0 'phi.test';
			call X509.MatchesHost: addr chain:0 '10.0.2.2';
			call X509.Time: chain:0.not_before chain:0.not_before_length;
			call X509.Time: chain:0.not_after chain:0.not_after_length;
			call X509.CheckSignature: addr chain:0 addr real_root;
			call X509.CheckSignature: addr chain:0 addr chain:1;
			call X509.CheckSignature: addr chain:0 addr chain:0;
			call X509.CheckSignature: addr chain:1 addr chain:0;
			call X509.CheckSignature: addr real_leaf addr chain:0;
			call X509.Forget;
			call X509.Chain: addr chain:0 2 'phi.test';
			call X509.Chain: addr chain:0 1 'phi.test';
		;;
		call Unload;
	[end]

	# a handshake message, or records, to a client or a server where it would come
	[Tls: u32 kind: 0; ptr<u8> hex: 0; u32 n: 0;]
		ptr<u8> data: (Load: hex n);
		if kind is 0 or kind is 6 or kind is 8
			call Tls13.Server: addr session addr identity 'h2 http/1.1';
		;;
		else
			call Tls13.Client: addr session 'phi.test' 'h2 http/1.1';
		;;
		if kind is 0
			call Tls13.HandleMessage: addr session data n;
		;;
		elif kind is 1
			session.messages_length is n;
			call Tls13.HandleMessage: addr session data n;
		;;
		elif kind is 7 or kind is 8
			u32 fits: n;
			if fits > session.room
				fits is session.room;
			;;
			call Bytes.Copy: (Tls13.Room: addr session) data fits;
			call Tls13.Received: addr session fits;
		;;
		elif kind is 6
			# the real ClientHello, then this as its Finished
			call Tls13.HandleMessage: addr session addr real_hello 189;
			if not session.failed
				call Tls13.HandleMessage: addr session data n;
			;;
		;;
		else
			# a client past the ServerHello: the real messages before this one, then it
			session.stage is Tls13.CLIENT_HANDSHAKING;
			if kind >= 3
				call Tls13.HandleMessage: addr session addr real_extensions 15;
			;;
			if kind >= 4 and not session.failed
				call Tls13.HandleMessage: addr session addr real_certificate 1078;
			;;
			if kind is 5
				session.verified is true;
			;;
			if not session.failed
				call Tls13.HandleMessage: addr session data n;
			;;
			# a changed Certificate, then the real CertificateVerify, which looks at the key it read
			if kind is 3 and not session.failed
				call Tls13.HandleMessage: addr session addr real_verify 79;
			;;
		;;
		call Tls13.Free: addr session;
		call Unload;
	[end]

	# a reply from the server on the thread, read through net.web into a block the size Read is given
	[Http: ptr<u8> hex: 0; u32 n: 0;]
		while answering
			call OS.Sleep: 1;
		;;
		reply_length is (Bytes.FromHex: hex addr reply 40000) as u32;
		int r: (Web.Get: url);
		if r >= 0
			int status: (Web.Status: r);
			u64 size: (Web.Size: r);
			ptr<u8> kind: new u8[64];
			int k: (Web.Header: r 'Content-Type' kind 64);
			free kind;
			ptr<u8> target: new u8[4096];
			int rounds: 0;
			int got: (Web.Read: r target 4096);
			while got > 0 and rounds < 100000
				got is (Web.Read: r target 4096);
				rounds++;
			;;
			free target;
			call Web.Close: r;
		;;
	[end]

	[Serve: int unused: 0;]
		while not stopping
			int c: (Tcp.Accept: listener);
			if c >= 0
				atomic answering is true;
				call Answer: c;
				atomic answering is false;
			;;
			else
				call OS.Sleep: 1;
			;;
		;;
	[end]

	# the request, up to its blank line, then the reply, and the connection closed
	[Answer: int c: 0;]
		int have: 0;
		int start: (OS.GetTicks);
		bln whole: false;
		while not whole and have < 4000 and (OS.GetTicks) - start < 2000
			int ready: (Tcp.Waiting: c);
			if ready < 0 break;
			if ready is 0
				call OS.Sleep: 1;
			;;
			else
				int got: (Tcp.Read: c addr request:have (4000 - have) as u32);
				if got < 0 break;
				have++ got;
				while int i: 3; i < have; i++;
					if request:i is 10 and request:(i - 1) is 13 and request:(i - 2) is 10 and request:(i - 3) is 13
						whole is true;
					;;
				;;
			;;
		;;
		if whole and (Tcp.Write: c addr reply reply_length) < 0
			have is 0;                        # (the client has gone: there's no one to tell)
		;;
		call Tcp.Close: c 0;
	[end]
}
";
    }
}
