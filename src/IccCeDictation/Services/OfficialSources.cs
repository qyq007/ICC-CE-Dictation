using System;
using System.Collections.Generic;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 内置的两个官方词库源：一个「快速访问」，一个「慢速访问」。
    ///
    /// ┌──────────────────────────────────────────────────────────────────┐
    /// │  两个源的内容完全一样，区别只是「数据从哪条路来」：                │
    /// │    快速访问 → 作者的虚拟主机镜像站（手动上传，国内直连快）         │
    /// │    慢速访问 → 词库仓库 GitHub Release 里的 index.json              │
    /// │  所以这不是语速差别，语速/间隔请在词库 settings 或面板里调。      │
    /// └──────────────────────────────────────────────────────────────────┘
    ///
    /// 词库数据放在独立仓库 qyq007/Dictation-wordbank：
    ///   · 那个仓库的 wordbanks/ 是源文件，index.json 由脚本生成；
    ///   · wordbank-release 工作流把索引发到滚动 Release「wordbanks」（慢速源）；
    ///   · 同一个工作流还会打一个 mirror.zip，作者下载后手动传到虚拟主机（快速源）。
    ///
    /// 官方源写死在代码里、不落配置文件，所以用户在界面上无法修改、也无法删除，
    /// 只能"选择"或"添加自己的源"。
    ///
    /// 索引里的词库地址是相对路径（wordbanks/xxx.json）：
    ///   · 镜像站：直接按目录取，等于把仓库当静态站点；
    ///   · Release：索引里带 base，插件按 base 去 raw.githubusercontent.com 取，
    ///     所以慢速源不需要额外托管，但国内访问 raw 会慢一些。
    ///
    /// 镜像站是免费虚拟主机（InfinityFree 系，*.gt.tc），每个请求会先回一段 JS 验证页，
    /// 由 <see cref="MirrorGuard"/> 用 AES 算出 __test cookie 后再取，用户无感。
    ///
    /// 留空或仍是 example.com 时，界面上会显示"官方源未配置"。
    /// </summary>
    public static class OfficialSources
    {
        /// <summary>
        /// 官方源 · 快速访问的站点根地址（虚拟主机，只能手动上传文件）。
        /// 只改这一处：索引地址 = MirrorRoot + "index.json"。
        /// 站点根目录下还挂着博客，所以镜像放在 /projects/Dictation-wordbank/wordbank/ 这个子目录里。
        /// </summary>
        public const string MirrorRoot = "https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbank/";

        /// <summary>
        /// 官方源 · 快速访问的索引地址。由 MirrorRoot 拼出来，别单独改。
        /// </summary>
        public static readonly string FastIndexUrl = MirrorRoot.TrimEnd('/') + "/index.json";

        /// <summary>
        /// 官方源 · 慢速访问。由词库仓库的 wordbank-release.yml 发布到滚动 Release「wordbanks」，
        /// 仓库地址变了这里也要跟着改。
        /// </summary>
        public const string SlowIndexUrl =
            "https://github.com/qyq007/Dictation-wordbank/releases/download/wordbanks/index.json";

        public const string FastId = "official-fast";
        public const string SlowId = "official-slow";

        /// <summary>v1.1 之前按学科分的官方源 Id，读旧配置时自动迁移到快速源。</summary>
        private const string LegacyEnglishId = "official-english";
        private const string LegacyChineseId = "official-chinese";

        private static readonly WordBookSource[] Items =
        {
            new WordBookSource
            {
                Id = FastId,
                Name = "官方源 · 快速访问",
                Url = FastIndexUrl,
                Description = "走作者的镜像站（虚拟主机，手动同步），国内直连通常最快。内容与慢速源相同。",
                IsOfficial = true,
                Enabled = true
            },
            new WordBookSource
            {
                Id = SlowId,
                Name = "官方源 · 慢速访问",
                Url = SlowIndexUrl,
                Description = "直接从词库仓库的 Release 取索引，不需要镜像；国内访问可能偏慢。内容与快速源相同。",
                IsOfficial = true,
                Enabled = true
            }
        };

        /// <summary>两个官方源（快速访问、慢速访问，顺序固定）。</summary>
        public static IReadOnlyList<WordBookSource> All
        {
            get { return Items; }
        }

        /// <summary>地址是否还是占位值（未配置）。</summary>
        public static bool IsPlaceholder(string url)
        {
            var value = (url ?? "").Trim();
            if (value.Length == 0) return true;
            return value.IndexOf("example.com", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>按 Id 找官方源。</summary>
        public static WordBookSource Find(string id)
        {
            foreach (var source in Items)
            {
                if (string.Equals(source.Id, id, StringComparison.OrdinalIgnoreCase)) return source;
            }
            return null;
        }

        /// <summary>官方 Id 前缀，用来清理用户配置里伪造的官方源。</summary>
        public static bool IsOfficialId(string id)
        {
            return !string.IsNullOrWhiteSpace(id)
                && id.StartsWith("official-", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 旧配置迁移：v1.1 的官方源是按学科分的（official-english / official-chinese），
        /// 现在两个源都同时含语文和英语，统一指向「快速访问」。
        /// </summary>
        public static string MigrateId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return id;

            if (string.Equals(id, LegacyEnglishId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, LegacyChineseId, StringComparison.OrdinalIgnoreCase))
                return FastId;

            return id;
        }
    }
}
