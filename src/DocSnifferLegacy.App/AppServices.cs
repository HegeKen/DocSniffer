using System;
using DocSnifferLegacy.Core.Extract;
using DocSnifferLegacy.Core.Index;
using DocSnifferLegacy.Core.Routing;

namespace DocSnifferLegacy.App
{
    /// <summary>
    /// 应用服务容器：索引服务、格式路由、批次与规则存储，以及全局任务忙闸
    /// （同一时刻只允许一个写索引/检测任务，对应各页面的按钮联动禁用）。
    /// </summary>
    internal sealed class AppServices : IDisposable
    {
        public readonly AppSettings Settings;
        public readonly FormatRouter Router;
        private volatile LuceneIndexService index;
        public readonly BatchStore Batches;
        public readonly RuleStore Rules;

        /// <summary>当前索引服务（设置页切换/迁移存储位置时会替换实例），读取方应每次经由本属性获取。</summary>
        public LuceneIndexService Index { get { return index; } }

        private readonly object workLock = new object();
        private bool busy;

        public event Action BusyChanged;

        public AppServices()
        {
            Settings = AppSettings.Load();
            ZipArchiveExtractor zipExtractor = new ZipArchiveExtractor();
            // 路由顺序即优先级：OOXML 在前（PK 结构的 .wps 优先按 OOXML 解析），OLE2 兜底旧版 WPS/DOC 系，
            // ZipArchiveExtractor 穿透压缩包（需要引用路由器自身，构建完成后注入）。
            Router = new FormatRouter(new ITextExtractor[]
            {
                new OoxmlExtractor(),
                new Ole2Extractor(),
                new OfdExtractor(),
                new PdfiumExtractor(),
                zipExtractor,
                new TextFileExtractor()
            });
            zipExtractor.InnerRouter = Router;
            index = new LuceneIndexService(
                string.IsNullOrEmpty(Settings.IndexDirectory) ? AppSettings.DefaultIndexPath : Settings.IndexDirectory);
            Batches = BatchStore.Load(System.IO.Path.Combine(AppSettings.BaseDirectory, "batches.xml"));
            Rules = RuleStore.Load(System.IO.Path.Combine(AppSettings.BaseDirectory, "rules.xml"));
        }

        public bool IsBusy { get { lock (workLock) { return busy; } } }

        /// <summary>
        /// 切换索引存储位置：原子替换索引服务实例并释放旧实例。
        /// 调用方必须保证没有扫描/删除等写任务在进行（见 <see cref="IsBusy"/>）；
        /// 迁移场景下应先释放旧实例（释放句柄后再搬移文件），最后调用本方法。
        /// </summary>
        public LuceneIndexService ReplaceIndex(string newPath)
        {
            LuceneIndexService fresh = new LuceneIndexService(newPath);
            LuceneIndexService old = index;
            index = fresh;
            if (old != null)
            {
                try { old.Dispose(); } catch (Exception) { }
            }
            return fresh;
        }

        public long TotalDocs
        {
            get { try { return Index.TotalDocs; } catch (Exception) { return 0; } }
        }

        /// <summary>尝试占用任务闸；false 表示已有任务在进行。</summary>
        public bool TryBeginWork()
        {
            lock (workLock)
            {
                if (busy) return false;
                busy = true;
            }
            Action h = BusyChanged;
            if (h != null) h();
            return true;
        }

        public void EndWork()
        {
            lock (workLock)
            {
                busy = false;
            }
            Action h = BusyChanged;
            if (h != null) h();
        }

        public void Dispose()
        {
            Index.Dispose();
        }
    }
}
