using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;

namespace DocSnifferLegacy.App
{
    /// <summary>一次目录导入对应一个批次（对齐 DocSniffer 的批次模型）。</summary>
    public sealed class BatchInfo
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public string RootPath = string.Empty;
        public DateTime CreatedAt;
        /// <summary>
        /// 最近一次刷新（“更新”批次）的时间。旧版本保存的批次没有该字段，
        /// 加载时回填为 <see cref="CreatedAt"/>；新建批次与创建时间相同。
        /// </summary>
        public DateTime UpdatedAt;
        public bool IncludeContent = true;

        /// <summary>展示用更新时间：缺失时回退到创建时间。</summary>
        public DateTime EffectiveUpdatedAt
        {
            get { return UpdatedAt == DateTime.MinValue ? CreatedAt : UpdatedAt; }
        }
    }

    /// <summary>批次登记表：持久化到 %APPDATA%\DocSnifferLegacy\batches.xml。</summary>
    public sealed class BatchStore
    {
        private readonly string path;
        public readonly object SyncRoot = new object();
        public List<BatchInfo> Items = new List<BatchInfo>();

        private BatchStore(string path)
        {
            this.path = path;
        }

        public static BatchStore Load(string path)
        {
            var store = new BatchStore(path);
            try
            {
                if (File.Exists(path))
                {
                    var serializer = new XmlSerializer(typeof(BatchStore));
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read))
                    {
                        var loaded = (BatchStore)serializer.Deserialize(fs);
                        if (loaded != null && loaded.Items != null)
                        {
                            store.Items = loaded.Items;
                            // 兼容旧版 batches.xml：缺少 UpdatedAt 时回退为创建时间
                            foreach (BatchInfo b in store.Items)
                            {
                                if (b.UpdatedAt == DateTime.MinValue) b.UpdatedAt = b.CreatedAt;
                            }
                        }
                    }
                }
            }
            catch (Exception) { }
            return store;
        }

        public void Save()
        {
            lock (SyncRoot)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var serializer = new XmlSerializer(typeof(BatchStore));
                    using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
                    {
                        serializer.Serialize(fs, this);
                    }
                }
                catch (Exception) { }
            }
        }

        public BatchInfo Find(string id)
        {
            lock (SyncRoot)
            {
                foreach (BatchInfo b in Items)
                {
                    if (b.Id == id) return b;
                }
                return null;
            }
        }

        public void Add(BatchInfo batch)
        {
            lock (SyncRoot)
            {
                Items.Add(batch);
                Save();
            }
        }

        /// <summary>记录批次刚被刷新一次；返回是否找到该批次。</summary>
        public bool Touch(string id)
        {
            lock (SyncRoot)
            {
                bool found = false;
                foreach (BatchInfo b in Items)
                {
                    if (b.Id != id) continue;
                    b.UpdatedAt = DateTime.Now;
                    found = true;
                }
                if (found) Save();
                return found;
            }
        }

        public void Remove(string id)
        {
            lock (SyncRoot)
            {
                for (int i = Items.Count - 1; i >= 0; i--)
                {
                    if (Items[i].Id == id) Items.RemoveAt(i);
                }
                Save();
            }
        }

        public void Clear()
        {
            lock (SyncRoot)
            {
                Items.Clear();
                Save();
            }
        }
    }
}
