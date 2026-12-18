using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using TrustSP.Models.Search;
using Xunit;

namespace TrustSP.Tests
{
    /// <summary>
    /// 搜索登记清单与界面定位标记的交叉检查：新增功能时漏登记或漏打标记，这里会直接报错并指出是哪一条。
    /// </summary>
    public class SearchCatalogTests
    {
        private static string ProjectRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TrustSP.csproj")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }

        private static HashSet<string> CollectStaticAnchorIds(string root)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Views"), "*.xaml", SearchOption.AllDirectories))
            {
                XDocument doc;
                try { doc = XDocument.Load(file); }
                catch (Exception ex) { throw new InvalidDataException($"XAML 解析失败: {file}", ex); }

                foreach (var attr in doc.Descendants().Attributes().Where(a => a.Name.LocalName == "Searchable.Id"))
                {
                    var value = attr.Value.Trim();
                    if (value.Length > 0 && !value.Contains('{'))
                        ids.Add(value);
                }
            }
            return ids;
        }

        private static Dictionary<string, string> LoadTranslations(string root, string code)
        {
            var path = Path.Combine(root, "Assets", "Translations", $"{code}.json");
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                   ?? throw new InvalidDataException($"翻译文件为空: {path}");
        }

        [Fact]
        public void Entries_HaveUniqueIdAndLocation()
        {
            var duplicates = SearchCatalog.Entries
                .GroupBy(e => e.Id, StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            Assert.True(duplicates.Count == 0, "清单里有重复编号: " + string.Join(", ", duplicates));

            foreach (var entry in SearchCatalog.Entries)
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Name), $"{entry.Id} 缺少名称");
                Assert.NotNull(entry.PageType);
                Assert.False(string.IsNullOrWhiteSpace(entry.AnchorId), $"{entry.Id} 缺少定位标记编号");
                Assert.Equal(entry.Id, entry.AnchorId);
            }
        }

        [Fact]
        public void Anchors_MatchBetweenCatalogAndXaml()
        {
            var xamlIds = CollectStaticAnchorIds(ProjectRoot());
            var catalogIds = SearchCatalog.Entries.Select(e => e.AnchorId!).ToHashSet(StringComparer.Ordinal);

            var missingInXaml = catalogIds.Except(xamlIds).ToList();
            var missingInCatalog = xamlIds.Except(catalogIds).ToList();

            Assert.True(missingInXaml.Count == 0,
                "清单里登记了，但界面上找不到对应标记: " + string.Join(", ", missingInXaml));
            Assert.True(missingInCatalog.Count == 0,
                "界面上打了标记，但没有登记进搜索清单: " + string.Join(", ", missingInCatalog));
        }

        [Theory]
        [InlineData("en")]
        [InlineData("zh-Hant")]
        [InlineData("ja")]
        [InlineData("ko")]
        public void NamesAndLocations_AreTranslated(string code)
        {
            var dict = LoadTranslations(ProjectRoot(), code);

            foreach (var entry in SearchCatalog.Entries)
            {
                Assert.True(dict.ContainsKey(entry.Name), $"[{code}] 名称缺少翻译: {entry.Name}（{entry.Id}）");
                foreach (var segment in entry.Location.Split(" › ", StringSplitOptions.RemoveEmptyEntries))
                    Assert.True(dict.ContainsKey(segment), $"[{code}] 位置缺少翻译: {segment}（{entry.Id}）");
            }

            foreach (var key in new[] { "搜索", "输入功能名称或关键词", "迷茫只是暂时的！输入功能名称或关键词，搜索本程序的所有功能", "找到 {0} 条相关功能", "搜索历史", "清空历史", "仅显示前 20 条结果，请输入更具体的关键词", "未开放" })
                Assert.True(dict.ContainsKey(key), $"[{code}] 搜索页文案缺少翻译: {key}");
        }

        [Fact]
        public void DynamicKeywords_TargetKnownEntries()
        {
            var ids = SearchCatalog.DynamicKeywords.Keys;
            foreach (var id in ids)
                Assert.True(id.StartsWith("tool:") || id.StartsWith("activity:"),
                    $"动态关键词的编号应以 tool: 或 activity: 开头: {id}");
        }
    }
}
