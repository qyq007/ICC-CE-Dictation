using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 词库源的读取：拉取 index.json → 列出词库 → 拉取具体词库文件。
    ///
    /// 设计要点：
    ///   · 远程源与本地源用同一套代码，区别只在"怎么拿到文本"；
    ///   · 远程内容全部落盘缓存（sources/&lt;源Id&gt;/），断网也能继续用上次的词库；
    ///   · 默认缓存优先，点「刷新」才强制联网，避免每次开面板都等网络。
    /// </summary>
    public sealed class WordBookSourceService
    {
        private static readonly HttpClient Client = CreateClient();

        private readonly string _cacheRoot;

        static WordBookSourceService()
        {
            try
            {
                // 本地/远程词库都可能是 GB18030 存的，先注册编码提供程序
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            }
            catch (Exception)
            {
                // 注册失败只影响非 UTF-8 文件
            }
        }

        public WordBookSourceService(string cacheRoot)
        {
            _cacheRoot = cacheRoot;
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            try
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("IccCeDictation/1.0 (+ICC-CE plugin)");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
            }
            catch (Exception)
            {
                // 头设置失败不影响请求
            }
            return client;
        }

        #region 索引

        /// <summary>读取源的词库列表。refresh=true 时强制联网。</summary>
        public async Task<SourceIndex> LoadIndexAsync(WordBookSource source, bool refresh, CancellationToken ct)
        {
            if (source == null) throw new ArgumentNullException("source");

            var url = (source.Url ?? "").Trim();
            if (url.Length == 0) throw new InvalidOperationException("词库源地址为空");

            // GitHub 的网页地址（仓库 / tree / blob）换成能直接下载的 raw 地址，
            // 这样源地址可以直接照仓库目录填。
            url = NormalizeRemoteUrl(url);

            string text;
            string baseUrl;

            if (source.IsRemote)
            {
                var cache = IndexCachePath(source);
                if (!refresh && File.Exists(cache))
                {
                    try
                    {
                        text = File.ReadAllText(cache, Encoding.UTF8);
                        baseUrl = url;
                        var cached = ParseIndex(text, baseUrl);
                        // ParseIndex 可能已经从索引里读到了 base，别覆盖它
                        if (string.IsNullOrWhiteSpace(cached.BaseUrl)) cached.BaseUrl = baseUrl;
                        return cached;
                    }
                    catch (Exception)
                    {
                        // 缓存坏了就重新下载
                    }
                }

                text = await DownloadAsync(url, ct).ConfigureAwait(false);
                WriteCache(cache, text);
                baseUrl = url;
            }
            else
            {
                var path = ResolveLocalIndexPath(url);
                if (!File.Exists(path))
                    throw new FileNotFoundException(
                        "找不到索引文件：" + path + "（源的地址可以填 index.json 的网址，或包含 index.json 的目录）");

                text = File.ReadAllText(path);
                baseUrl = path;
            }

            var index = ParseIndex(text, baseUrl);
            if (string.IsNullOrWhiteSpace(index.BaseUrl)) index.BaseUrl = baseUrl;
            return index;
        }

        /// <summary>解析索引文本，相对地址按 baseUrl 解析成绝对地址。</summary>
        public static SourceIndex ParseIndex(string json, string baseUrl)
        {
            var index = new SourceIndex { BaseUrl = baseUrl ?? "" };
            var rootBase = index.BaseUrl;

            using (var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            }))
            {
                var root = doc.RootElement;

                JsonElement array;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    array = root;
                }
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    index.Schema = GetString(root, "schema", "$schema");
                    index.Name = GetString(root, "name", "title", "名称");
                    index.Description = GetString(root, "description", "desc", "说明");
                    index.Updated = GetString(root, "updated", "更新时间");
                    index.Settings = WordBookStore.ParseSourceSettings(root);

                    // base：词库相对地址的根。Release 版的索引里写的是 raw 地址，
                    // 因为 releases/download/ 下并没有 wordbanks/ 目录。
                    var declaredBase = GetString(root, "base", "root", "baseUrl", "根");
                    if (declaredBase.Length > 0)
                    {
                        rootBase = ResolveBase(declaredBase, rootBase);
                        index.BaseUrl = rootBase;
                    }

                    if (!TryGetBooks(root, out array))
                        throw new InvalidDataException("索引里没有找到词库列表（books / 词库）");
                }
                else
                {
                    throw new InvalidDataException("索引根节点既不是对象也不是数组");
                }

                foreach (var element in array.EnumerateArray())
                {
                    var book = ReadBookRef(element);
                    if (book == null) continue;
                    book.ResolvedUrl = ResolveAddress(rootBase, book.Url);
                    index.Books.Add(book);
                }
            }

            return index;
        }

        /// <summary>把索引里的 base 归一成"目录地址"：绝对化、去掉 index.json、补结尾斜杠。</summary>
        private static string ResolveBase(string declared, string indexBase)
        {
            var value = (declared ?? "").Trim();
            if (value.Length == 0) return indexBase;

            var resolved = ResolveAddress(indexBase, value);
            if (string.IsNullOrWhiteSpace(resolved)) return indexBase;

            if (resolved.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || resolved.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                resolved = NormalizeRemoteUrl(resolved);
                if (resolved.EndsWith("/index.json", StringComparison.OrdinalIgnoreCase))
                    resolved = resolved.Substring(0, resolved.Length - "/index.json".Length);
                if (!resolved.EndsWith("/", StringComparison.Ordinal)) resolved += "/";
                return resolved;
            }

            return resolved;
        }

        private static bool TryGetBooks(JsonElement obj, out JsonElement array)
        {
            foreach (var name in new[] { "books", "wordbooks", "list", "items", "词库" })
            {
                if (obj.TryGetProperty(name, out array) && array.ValueKind == JsonValueKind.Array)
                    return true;
            }
            array = default;
            return false;
        }

        private static BookRef ReadBookRef(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                // 简写：只给一个文件名
                var url = (element.GetString() ?? "").Trim();
                if (url.Length == 0) return null;
                return new BookRef
                {
                    Id = Path.GetFileNameWithoutExtension(url),
                    Name = Path.GetFileNameWithoutExtension(url),
                    Url = url
                };
            }

            if (element.ValueKind != JsonValueKind.Object) return null;

            var book = new BookRef
            {
                Id = GetString(element, "id", "bookId", "标识"),
                Name = GetString(element, "name", "title", "名称"),
                Subject = GetString(element, "subject", "学科"),
                Language = GetString(element, "language", "lang", "语言"),
                Description = GetString(element, "description", "desc", "说明"),
                Version = GetString(element, "version", "版本"),
                Url = GetString(element, "url", "file", "path", "地址")
            };

            JsonElement count;
            if (element.TryGetProperty("count", out count) && count.ValueKind == JsonValueKind.Number
                && count.TryGetInt32(out var number))
                book.Count = number;

            if (string.IsNullOrWhiteSpace(book.Url)) return null;
            if (string.IsNullOrWhiteSpace(book.Id)) book.Id = Path.GetFileNameWithoutExtension(book.Url);
            if (string.IsNullOrWhiteSpace(book.Name)) book.Name = book.Id;

            // 目录层级：索引里写了就用；没写就按相对地址推（wordbanks/english/人教版/八年级/unit1.json）
            book.Group = GetString(element, "group", "dir", "folder", "分组", "目录").Replace('\\', '/').Trim('/');
            if (book.Group.Length == 0) book.Group = DeriveGroup(book.Url, book.Subject);

            return book;
        }

        /// <summary>
        /// 从相对地址推目录层级：wordbanks/english/人教版/八年级/unit1.json → 人教版/八年级。
        /// 只处理以 wordbanks/ 开头的相对地址，绝对地址（raw、镜像站）推不出来，交给索引里的 group。
        /// 第一段如果是学科（english / 语文 …），只是仓库里用来分类的，不算进显示层级。
        /// </summary>
        internal static string DeriveGroup(string url, string subject)
        {
            var path = (url ?? "").Replace('\\', '/').Trim();
            if (path.Length == 0) return "";

            var cut = path.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) path = path.Substring(0, cut);
            if (path.IndexOf("://", StringComparison.Ordinal) >= 0) return "";

            path = path.TrimStart('.', '/');
            const string marker = "wordbanks/";
            if (!path.StartsWith(marker, StringComparison.OrdinalIgnoreCase)) return "";

            path = path.Substring(marker.Length);
            var slash = path.LastIndexOf('/');
            if (slash <= 0) return "";

            var parts = path.Substring(0, slash).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "";

            var target = NormalizeSubject(subject);
            var start = (target.Length > 0 && NormalizeSubject(parts[0]) == target) ? 1 : 0;

            var kept = new List<string>();
            for (int i = start; i < parts.Length; i++) kept.Add(parts[i]);
            return string.Join("/", kept);
        }

        /// <summary>学科别名归一，只用于判断目录名是不是「学科层」。</summary>
        private static string NormalizeSubject(string value)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "english":
                case "en":
                case "英语":
                case "英文":
                    return "english";
                case "chinese":
                case "zh":
                case "cn":
                case "语文":
                case "中文":
                    return "chinese";
                default:
                    return "";
            }
        }

        private static string GetString(JsonElement obj, params string[] keys)
        {
            foreach (var key in keys)
            {
                JsonElement value;
                if (!obj.TryGetProperty(key, out value)) continue;
                if (value.ValueKind == JsonValueKind.String) return (value.GetString() ?? "").Trim();
                if (value.ValueKind == JsonValueKind.Number) return value.ToString();
            }
            return "";
        }

        #endregion

        #region 词库

        /// <summary>读取一个词库文件。refresh=true 时强制联网。</summary>
        public async Task<WordBook> LoadBookAsync(WordBookSource source, BookRef book, bool refresh, CancellationToken ct)
        {
            if (book == null) throw new ArgumentNullException("book");

            string text;

            if (source != null && source.IsRemote)
            {
                var url = !string.IsNullOrWhiteSpace(book.ResolvedUrl)
                    ? book.ResolvedUrl
                    : ResolveAddress(source.Url, book.Url);

                if (string.IsNullOrWhiteSpace(url))
                    throw new InvalidOperationException("词库没有配置地址");

                var cache = BookCachePath(source, book);
                if (!refresh && File.Exists(cache))
                {
                    try
                    {
                        text = File.ReadAllText(cache, Encoding.UTF8);
                        return ParseBookOrThrow(text, book);
                    }
                    catch (Exception)
                    {
                        // 缓存坏了，走网络
                    }
                }

                text = await DownloadAsync(url, ct).ConfigureAwait(false);
                WriteCache(cache, text);
                return ParseBookOrThrow(text, book);
            }

            var path = book.ResolvedUrl;
            if (string.IsNullOrWhiteSpace(path))
                path = ResolveAddress(source == null ? "" : source.Url, book.Url);

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new FileNotFoundException("找不到词库文件：" + (path ?? book.Url));

            text = File.ReadAllText(path);
            return ParseBookOrThrow(text, book);
        }

        private static WordBook ParseBookOrThrow(string text, BookRef book)
        {
            string error;
            var result = WordBookStore.ParseBook(text, out error);
            if (error != null) throw new InvalidDataException(error);

            if (string.IsNullOrWhiteSpace(result.Name) && book != null) result.Name = book.Name;
            if (string.IsNullOrWhiteSpace(result.Id) && book != null) result.Id = book.Id;
            if (string.IsNullOrWhiteSpace(result.Subject) && book != null) result.Subject = book.Subject;
            if (string.IsNullOrWhiteSpace(result.Language) && book != null) result.Language = book.Language;
            return result;
        }

        #endregion

        #region 地址与缓存

        /// <summary>
        /// 把 GitHub 的网页地址换成能直接下载的地址，让源可以"按仓库目录"填：
        ///
        ///   https://github.com/o/r                          → raw .../o/r/main/index.json
        ///   https://github.com/o/r/tree/main/wordbanks      → raw .../o/r/main/wordbanks/index.json
        ///   https://github.com/o/r/blob/main/wordbanks/a.json → raw .../o/r/main/wordbanks/a.json
        ///
        /// releases/download/... 之类本身就能直接下载，原样返回；非 GitHub 地址也原样返回。
        /// </summary>
        public static string NormalizeRemoteUrl(string url)
        {
            var value = (url ?? "").Trim();
            if (value.Length == 0) return value;

            if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return value;

            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) return value;

            var host = uri.Host ?? "";
            if (!host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                && !host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
                return value;

            var segments = uri.AbsolutePath.Trim('/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2) return value;

            var owner = segments[0];
            var repo = segments[1];
            if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                repo = repo.Substring(0, repo.Length - 4);

            var kind = segments.Length >= 3 ? segments[2] : "";

            if (string.Equals(kind, "releases", StringComparison.OrdinalIgnoreCase))
                return value;

            if (string.Equals(kind, "blob", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "tree", StringComparison.OrdinalIgnoreCase))
            {
                if (segments.Length < 4) return value;   // 少了分支名

                var reference = segments[3];
                var path = JoinSegments(segments, 4);

                if (string.Equals(kind, "tree", StringComparison.OrdinalIgnoreCase))
                    path = path.Length == 0 ? "index.json" : path + "/index.json";

                return "https://raw.githubusercontent.com/" + owner + "/" + repo + "/" + reference + "/" + path;
            }

            if (kind.Length == 0)
                return "https://raw.githubusercontent.com/" + owner + "/" + repo + "/main/index.json";

            return value;
        }

        private static string JoinSegments(string[] segments, int start)
        {
            if (segments.Length <= start) return "";

            var builder = new StringBuilder();
            for (int i = start; i < segments.Length; i++)
            {
                if (builder.Length > 0) builder.Append('/');
                builder.Append(segments[i]);
            }
            return builder.ToString();
        }

        /// <summary>把相对地址按索引地址解析成绝对地址（支持 http 与本地路径）。</summary>
        public static string ResolveAddress(string baseUrl, string relative)
        {
            var rel = (relative ?? "").Trim();
            if (rel.Length == 0) return "";
            if (rel.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return NormalizeRemoteUrl(rel);
            if (Path.IsPathRooted(rel)) return rel;

            var baseValue = (baseUrl ?? "").Trim();
            if (baseValue.Length == 0) return rel;

            try
            {
                if (baseValue.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || baseValue.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    var uri = new Uri(new Uri(baseValue), rel.Replace('\\', '/'));
                    return NormalizeRemoteUrl(uri.ToString());
                }

                var dir = Directory.Exists(baseValue)
                    ? baseValue
                    : Path.GetDirectoryName(baseValue);
                if (string.IsNullOrEmpty(dir)) return rel;
                return Path.GetFullPath(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception)
            {
                return rel;
            }
        }

        /// <summary>源地址是目录时自动补 index.json。</summary>
        private static string ResolveLocalIndexPath(string url)
        {
            var path = (url ?? "").Trim();

            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try { path = new Uri(path).LocalPath; }
                catch (Exception) { }
            }

            try
            {
                if (Directory.Exists(path))
                    return Path.Combine(path, "index.json");
            }
            catch (Exception)
            {
                // 非法路径直接返回，交给上层报错
            }

            return path;
        }

        private string IndexCachePath(WordBookSource source)
        {
            return Path.Combine(SourceCacheFolder(source), "index.json");
        }

        private string BookCachePath(WordBookSource source, BookRef book)
        {
            var name = SafeFileName(string.IsNullOrWhiteSpace(book.Id) ? book.Url : book.Id);
            return Path.Combine(SourceCacheFolder(source), name + ".json");
        }

        private string SourceCacheFolder(WordBookSource source)
        {
            var id = string.IsNullOrWhiteSpace(source.Id) ? "unknown" : source.Id;
            return Path.Combine(_cacheRoot, SafeFileName(id));
        }

        private static string SafeFileName(string value)
        {
            var name = (value ?? "").Trim();
            if (name.Length == 0) return "untitled";

            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');

            name = name.Replace('/', '_').Replace('\\', '_').Replace(':', '_');
            if (name.Length > 80) name = name.Substring(0, 80);
            return name;
        }

        private static void WriteCache(string path, string text)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // 缓存写不进去不影响本次使用
            }
        }

        /// <summary>缓存里是否已经有这个词库（用于断网时的提示）。</summary>
        public bool HasCachedBook(WordBookSource source, BookRef book)
        {
            try
            {
                return source != null && File.Exists(BookCachePath(source, book));
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region 下载

        private static async Task<string> DownloadAsync(string url, CancellationToken ct)
        {
            try
            {
                var text = await GetTextAsync(url, GetCookie(url), ct).ConfigureAwait(false);

                // 免费虚拟主机（InfinityFree 系）先给一段浏览器验证页，算出 __test 再要一次
                if (MirrorGuard.LooksLikeChallenge(text))
                {
                    var ticket = MirrorGuard.Solve(text);
                    if (string.IsNullOrEmpty(ticket))
                        throw new InvalidOperationException(
                            "镜像站要求浏览器验证，插件读不到内容：" + url
                            + "。可以先用「慢速访问」，或把镜像换到不做验证的静态主机。");

                    StoreCookie(url, ticket);
                    text = await GetTextAsync(MirrorGuard.WithProbe(url), ticket, ct).ConfigureAwait(false);

                    if (MirrorGuard.LooksLikeChallenge(text))
                        throw new InvalidOperationException("镜像站的浏览器验证没有通过：" + url);
                }

                return text;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException("网络请求失败（" + url + "）：" + ex.Message, ex);
            }
            catch (TaskCanceledException ex)
            {
                throw new InvalidOperationException("请求超时（" + url + "），请检查网络或换个源。", ex);
            }
        }

        private static async Task<string> GetTextAsync(string url, string cookie, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (!string.IsNullOrEmpty(cookie))
                    request.Headers.TryAddWithoutValidation("Cookie", "__test=" + cookie);

                using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                    .ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException(DescribeStatus((int)response.StatusCode, url));

                    var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    return DecodeText(bytes);
                }
            }
        }

        /// <summary>镜像站的验证 cookie，按站点缓存（主机返回的有效期是 6 小时，这里留点余量）。</summary>
        private static readonly Dictionary<string, CookieTicket> Cookies =
            new Dictionary<string, CookieTicket>(StringComparer.OrdinalIgnoreCase);

        private static readonly object CookieLock = new object();

        private sealed class CookieTicket
        {
            public string Value;
            public DateTime ExpiresUtc;
        }

        private static string GetCookie(string url)
        {
            var host = HostOf(url);
            if (host.Length == 0) return null;

            lock (CookieLock)
            {
                CookieTicket ticket;
                if (!Cookies.TryGetValue(host, out ticket)) return null;
                if (ticket.ExpiresUtc <= DateTime.UtcNow)
                {
                    Cookies.Remove(host);
                    return null;
                }
                return ticket.Value;
            }
        }

        private static void StoreCookie(string url, string value)
        {
            var host = HostOf(url);
            if (host.Length == 0 || string.IsNullOrEmpty(value)) return;

            lock (CookieLock)
            {
                Cookies[host] = new CookieTicket
                {
                    Value = value,
                    ExpiresUtc = DateTime.UtcNow.AddHours(5.5)
                };
            }
        }

        private static string HostOf(string url)
        {
            Uri uri;
            if (Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return uri.Host;
            return "";
        }

        private static string DescribeStatus(int code, string url)
        {
            switch (code)
            {
                case 401:
                case 403:
                    return "没有访问权限（HTTP " + code + "）：" + url;
                case 404:
                    return "地址不存在（HTTP 404）：" + url;
                default:
                    return "服务器返回 HTTP " + code + "：" + url;
            }
        }

        /// <summary>按 BOM / UTF-8 解码，失败再退回 GB18030（老师可能用记事本存过 ANSI）。</summary>
        private static string DecodeText(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                try
                {
                    return Encoding.GetEncoding("gb18030").GetString(bytes);
                }
                catch (Exception)
                {
                    return Encoding.UTF8.GetString(bytes);
                }
            }
        }

        #endregion
    }
}
