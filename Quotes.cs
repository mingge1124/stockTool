using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace StockWidget
{
    internal sealed class Stock
    {
        public string Code, Initials;
        public Stock(string code, string initials) { Code = code; Initials = initials; }
    }

    internal static class Watchlist
    {
        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "行情小窗", "settings.xml");

        public static List<Stock> Load(out bool showChange)
        {
            showChange = false;
            if (File.Exists(FilePath)) {
                var root = XElement.Load(FilePath);
                bool.TryParse((string)root.Attribute("showChange"), out showChange);
                var items = root.Elements("stock").Select(x => new Stock(Feed.Normalize((string)x.Attribute("code")), Feed.Label((string)x.Attribute("initials")))).ToList();
                if (items.Count > 0) return items;
                var oldCode = Feed.Normalize((string)root.Element("symbol"));
                var oldLabel = Feed.Label((string)root.Element("label"));
                return new List<Stock> { new Stock(oldCode, oldLabel) };
            }
            return new List<Stock> { new Stock("sh600519", "GZMT") };
        }

        public static void Save(IEnumerable<Stock> stocks, bool showChange)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var temp = FilePath + ".tmp";
            new XElement("settings", new XAttribute("showChange", showChange), stocks.Select(s => new XElement("stock", new XAttribute("code", s.Code),
                new XAttribute("initials", s.Initials)))).Save(temp);
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
            else File.Move(temp, FilePath);
        }

        public static List<Stock> Parse(string text)
        {
            var stocks = new List<Stock>();
            var seen = new HashSet<string>();
            foreach (var line in text.Split('\n')) {
                var parts = Regex.Split(line.Trim(), @"\s+");
                if (parts[0].Length == 0) continue;
                string code = Feed.Normalize(parts[0]);
                string initials = parts.Length > 1 ? Feed.Label(parts[1]) : "";
                if (parts.Length > 2 || (parts.Length == 2 && initials == ""))
                    throw new FormatException("自定义缩写请使用 1 至 24 个英文字母或数字，以字母开头。");
                if (!seen.Add(code)) throw new FormatException("代码 " + code + " 重复了，请保留一行。");
                stocks.Add(new Stock(code, initials));
            }
            if (stocks.Count == 0) throw new FormatException("请至少填写一个股票代码。");
            return stocks;
        }
    }

    internal sealed class Quote
    {
        public string Price, Stamp, Change;
    }

    internal static class Feed
    {
        static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        public static string Label(string value)
        {
            string s = (value ?? "").Trim().ToUpperInvariant();
            return Regex.IsMatch(s, @"^[A-Z][A-Z0-9]{0,23}$") ? s : "";
        }
        public static string Normalize(string input)
        {
            string raw = (input ?? "").Trim(), s = raw.ToUpperInvariant();
            if (Regex.IsMatch(s, @"^(SH|SZ)\d{6}$|^HK\d{5}$")) return s.ToLowerInvariant();
            if (Regex.IsMatch(s, @"^[0-9]{6}$")) return ("569".Contains(s.Substring(0, 1)) ? "sh" : "sz") + s;
            if (Regex.IsMatch(s, @"^[0-9]{5}$")) return "hk" + s;
            if (raw.StartsWith("us", StringComparison.Ordinal) && raw.Length > 2) s = s.Substring(2);
            if (Regex.IsMatch(s, @"^[A-Z]{1,6}(\.[A-Z])?$")) return "us" + s;
            throw new FormatException("代码格式有误，可填写 600519、hk00700 或 AAPL。");
        }

        public static async Task<string> Initials(string code)
        {
            var id = code.Substring(2);
            var raw = await Client.GetStringAsync("https://smartbox.gtimg.cn/s3/?t=all&q=" + Uri.EscapeDataString(id)).ConfigureAwait(false);
            var start = raw.IndexOf('"'); var end = raw.LastIndexOf('"');
            if (end > start && start >= 0) {
                foreach (var row in raw.Substring(start + 1, end - start - 1).Split('^')) {
                    var f = row.Split('~');
                    if (f.Length < 4 || f[0] != code.Substring(0, 2)) continue;
                    if (!f[1].Equals(id, StringComparison.OrdinalIgnoreCase) &&
                        !(f[0] == "us" && f[1].StartsWith(id + ".", StringComparison.OrdinalIgnoreCase))) continue;
                    var label = Label(f[3]);
                    if (label.Length > 0) return label;
                }
            }
            throw new FormatException(code + " 未返回首字母，请在代码后填写自定义缩写。");
        }

        public static async Task<Dictionary<string, Quote>> Read(IEnumerable<string> codes)
        {
            var result = new Dictionary<string, Quote>(StringComparer.OrdinalIgnoreCase);
            var list = codes.ToList();
            for (int i = 0; i < list.Count; i += 60) {
                var url = "https://qt.gtimg.cn/q=" + string.Join(",", list.Skip(i).Take(60)) + "&_=" + DateTime.UtcNow.Ticks;
                var bytes = await Client.GetByteArrayAsync(url).ConfigureAwait(false);
                var raw = Encoding.GetEncoding(936).GetString(bytes);
                foreach (Match row in Regex.Matches(raw, "v_([a-zA-Z0-9._]+)=\"([^\"\r\n]+)\"")) {
                    var fields = row.Groups[2].Value.Split('~'); decimal price;
                    if (fields.Length <= 30 || fields[1].Length == 0) continue;
                    var valid = decimal.TryParse(fields[3], NumberStyles.Number, CultureInfo.InvariantCulture, out price) && price > 0;
                    var stamp = fields[30]; DateTime time;
                    if (DateTime.TryParseExact(stamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
                        stamp = time.ToString("yyyy-MM-dd HH:mm:ss");
                    decimal change = 0;
                    bool hasChange = valid && fields.Length > 32 && decimal.TryParse(fields[32], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out change);
                    result[row.Groups[1].Value] = new Quote { Price = valid ? fields[3] : "—", Stamp = stamp,
                        Change = hasChange ? change.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) : "—" };
                }
            }
            return result;
        }
    }
}
