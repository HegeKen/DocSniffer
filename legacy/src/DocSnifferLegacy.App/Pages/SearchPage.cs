using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using DocSnifferLegacy.Core.Index;
using DocSnifferLegacy.Core.Search;

namespace DocSnifferLegacy.App.Pages
{
    /// <summary>搜索页：批次范围选择 + 关键词输入 + 结果列表（含摘要列与命中高亮预览）。</summary>
    internal sealed class SearchPage : Panel
    {
        /// <summary>摘要列预生成的结果条数上限（摘要需重读文件，全部生成代价过高）。</summary>
        private const int SnippetPrefetchCount = 50;

        private readonly AppServices services;

        private ComboBox batchSelect;
        private ComboBox folderSelect;
        private ComboBox sortSelect;
        private CheckBox chkExact;
        private ToolTip tips;
        private TextBox txtQuery;
        private Button btnSearch;
        private Label metaLabel;
        private ListView lvResults;
        private RichTextBox preview;
        private string lastQuery;
        private int previewGeneration;
        private int folderGeneration;
        private bool reloadingBatches;
        private bool fillingFolders;
        private Thread worker;

        public SearchPage(AppServices services)
        {
            this.services = services;
            Dock = DockStyle.Fill;
            BackColor = Theme.Panel;
            Padding = new Padding(16);
            BuildUi();
        }

        private void BuildUi()
        {
            batchSelect = new ComboBox();
            batchSelect.DropDownStyle = ComboBoxStyle.DropDownList;
            batchSelect.Width = 210;
            batchSelect.Height = 28;
            batchSelect.FlatStyle = FlatStyle.Flat;
            batchSelect.Items.Add(new BatchOption(null, "全部索引"));
            batchSelect.SelectedIndex = 0;
            batchSelect.SelectedIndexChanged += delegate
            {
                if (!reloadingBatches) ReloadFolders();
            };

            folderSelect = new ComboBox();
            folderSelect.DropDownStyle = ComboBoxStyle.DropDownList;
            folderSelect.Height = 28;
            folderSelect.FlatStyle = FlatStyle.Flat;
            folderSelect.Items.Add(new FolderOption(null, "全部文件夹"));
            folderSelect.SelectedIndex = 0;

            sortSelect = new ComboBox();
            sortSelect.DropDownStyle = ComboBoxStyle.DropDownList;
            sortSelect.Height = 28;
            sortSelect.Width = 170;
            sortSelect.FlatStyle = FlatStyle.Flat;
            sortSelect.Items.Add(new SortOption(SearchSort.Relevance, "排序：相关性"));
            sortSelect.Items.Add(new SortOption(SearchSort.ModifiedDesc, "排序：修改时间（新→旧）"));
            sortSelect.Items.Add(new SortOption(SearchSort.ModifiedAsc, "排序：修改时间（旧→新）"));
            sortSelect.Items.Add(new SortOption(SearchSort.NameAsc, "排序：文件名（A→Z）"));
            sortSelect.Items.Add(new SortOption(SearchSort.NameDesc, "排序：文件名（Z→A）"));
            sortSelect.Items.Add(new SortOption(SearchSort.SizeDesc, "排序：大小（大→小）"));
            sortSelect.Items.Add(new SortOption(SearchSort.SizeAsc, "排序：大小（小→大）"));
            sortSelect.SelectedIndex = 0;

            chkExact = new CheckBox();
            chkExact.Text = "精确查找";
            chkExact.AutoSize = true;
            chkExact.Font = Theme.Body;
            chkExact.ForeColor = Theme.Text;
            chkExact.Cursor = Cursors.Hand;
            chkExact.CheckedChanged += delegate { AutoSearch(); };

            tips = new ToolTip();
            tips.SetToolTip(chkExact, "只返回包含与输入完全一致的短语的文件（不拆分关键词）");
            tips.SetToolTip(folderSelect, "按文件夹精确搜索（含子目录）");
            tips.SetToolTip(sortSelect, "结果排序");

            txtQuery = Theme.Input();

            btnSearch = Theme.PrimaryButton("搜索");
            btnSearch.Width = 92;
            btnSearch.Click += delegate { StartSearch(); };

            // 第一行：关键词 + 精确查找开关 + 搜索按钮
            var searchRow = new Panel();
            searchRow.Dock = DockStyle.Top;
            searchRow.Height = 36;
            searchRow.BackColor = Theme.Panel;
            searchRow.Controls.Add(txtQuery);
            searchRow.Controls.Add(chkExact);
            searchRow.Controls.Add(btnSearch);
            searchRow.Resize += delegate
            {
                int w = searchRow.ClientSize.Width;
                const int buttonW = 92;
                const int checkW = 88;
                btnSearch.Location = new Point(w - buttonW, 2);
                chkExact.SetBounds(w - buttonW - 10 - checkW, 7, checkW, 22);
                int inputW = w - buttonW - checkW - 30;
                txtQuery.SetBounds(0, 3, inputW > 80 ? inputW : 80, 28);
            };

            // 第二行：索引（批次）+ 文件夹 + 排序
            var filterRow = new Panel();
            filterRow.Dock = DockStyle.Top;
            filterRow.Height = 34;
            filterRow.BackColor = Theme.Panel;
            filterRow.Controls.Add(batchSelect);
            filterRow.Controls.Add(folderSelect);
            filterRow.Controls.Add(sortSelect);
            filterRow.Resize += delegate
            {
                int w = filterRow.ClientSize.Width;
                const int batchW = 210;
                int sortW = sortSelect.Width;
                batchSelect.SetBounds(0, 3, batchW, 28);
                sortSelect.SetBounds(w - sortW, 3, sortW, 28);
                int folderW = w - batchW - sortW - 20;
                folderSelect.SetBounds(batchW + 10, 3, folderW > 120 ? folderW : 120, 28);
            };

            // 选项就绪后再挂自动重搜事件，避免初始化时触发空搜索
            folderSelect.SelectedIndexChanged += delegate
            {
                if (!fillingFolders) AutoSearch();
            };
            sortSelect.SelectedIndexChanged += delegate { AutoSearch(); };

            metaLabel = Theme.Hint("输入关键词开始搜索。");
            metaLabel.Dock = DockStyle.Top;
            metaLabel.Height = 22;
            metaLabel.Padding = new Padding(0, 6, 0, 0);

            preview = new RichTextBox();
            preview.Dock = DockStyle.Bottom;
            preview.Height = 92;
            preview.ReadOnly = true;
            preview.BorderStyle = BorderStyle.FixedSingle;
            preview.BackColor = Theme.Panel;
            preview.Font = Theme.Body;
            preview.HideSelection = true;

            lvResults = new ListView();
            lvResults.View = View.Details;
            lvResults.FullRowSelect = true;
            lvResults.HideSelection = false;
            lvResults.Dock = DockStyle.Fill;
            lvResults.BorderStyle = BorderStyle.FixedSingle;
            lvResults.Columns.Add("文件名", 230);
            lvResults.Columns.Add("类型", 64);
            lvResults.Columns.Add("大小", 92, HorizontalAlignment.Right);
            lvResults.Columns.Add("修改时间", 130);
            lvResults.Columns.Add("得分", 60, HorizontalAlignment.Right);
            lvResults.Columns.Add("摘要", 340);
            lvResults.Columns.Add("路径", 420);
            lvResults.DoubleClick += delegate { OpenSelected(false); };
            lvResults.SelectedIndexChanged += delegate { StartPreview(); };
            try
            {
                typeof(ListView).InvokeMember("DoubleBuffered",
                    System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic, null, lvResults, new object[] { true });
            }
            catch (Exception) { }

            var menu = new ContextMenuStrip();
            var openItem = new ToolStripMenuItem("打开文件");
            openItem.Click += delegate { OpenSelected(false); };
            var openFolderItem = new ToolStripMenuItem("打开所在文件夹");
            openFolderItem.Click += delegate { OpenSelected(true); };
            menu.Items.Add(openItem);
            menu.Items.Add(openFolderItem);
            lvResults.ContextMenuStrip = menu;

            // Dock 布局按加入顺序的逆序处理：searchRow(top) → filterRow(top) → metaLabel(top)
            // → preview(bottom) → lvResults(fill)
            Controls.Add(lvResults);
            Controls.Add(preview);
            Controls.Add(metaLabel);
            Controls.Add(filterRow);
            Controls.Add(searchRow);
        }

        /// <summary>刷新批次下拉框（扫描/删除批次后由主窗体调用），并同步刷新文件夹列表。</summary>
        public void ReloadBatches()
        {
            object selected = batchSelect.SelectedItem;
            string selectedId = selected is BatchOption ? ((BatchOption)selected).Id : null;
            reloadingBatches = true;
            batchSelect.BeginUpdate();
            try
            {
                batchSelect.Items.Clear();
                batchSelect.Items.Add(new BatchOption(null, "全部索引"));
                lock (services.Batches.SyncRoot)
                {
                    foreach (BatchInfo b in services.Batches.Items)
                    {
                        long n = services.Index.DocCountForBatch(b.Id);
                        batchSelect.Items.Add(new BatchOption(b.Id, b.Name + "（" + n + " 个文档）"));
                    }
                }
                int restore = 0;
                for (int i = 0; i < batchSelect.Items.Count; i++)
                {
                    if (((BatchOption)batchSelect.Items[i]).Id == selectedId) { restore = i; break; }
                }
                batchSelect.SelectedIndex = restore;
            }
            finally
            {
                batchSelect.EndUpdate();
                reloadingBatches = false;
            }
            ReloadFolders();
        }

        /// <summary>后台加载当前索引（批次）下的文件夹列表，避免大索引阻塞界面。</summary>
        private void ReloadFolders()
        {
            string batchId = SelectedBatchId;
            string keep = SelectedFolderPath;
            int generation = ++folderGeneration;
            Thread t = new Thread(new ThreadStart(delegate
            {
                IList<FolderEntry> folders;
                try { folders = services.Index.ListFolders(batchId); }
                catch (Exception) { folders = new FolderEntry[0]; }
                Ui(delegate
                {
                    if (generation != folderGeneration) return; // 批次已切换，丢弃过期结果
                    FillFolders(folders, keep);
                });
            }));
            t.IsBackground = true;
            t.Start();
        }

        private void FillFolders(IList<FolderEntry> folders, string keepPath)
        {
            fillingFolders = true;
            folderSelect.BeginUpdate();
            try
            {
                folderSelect.Items.Clear();
                folderSelect.Items.Add(new FolderOption(null, "全部文件夹"));
                int restore = 0;
                if (folders != null)
                {
                    foreach (FolderEntry f in folders)
                    {
                        folderSelect.Items.Add(new FolderOption(f.Path, f.Path + "（" + f.Documents + "）"));
                        if (restore == 0 && keepPath != null
                            && string.Equals(f.Path, keepPath, StringComparison.OrdinalIgnoreCase))
                        {
                            restore = folderSelect.Items.Count - 1;
                        }
                    }
                }
                folderSelect.SelectedIndex = restore;
            }
            finally
            {
                folderSelect.EndUpdate();
                fillingFolders = false;
            }
        }

        private string SelectedBatchId
        {
            get
            {
                BatchOption opt = batchSelect.SelectedItem as BatchOption;
                return opt == null ? null : opt.Id;
            }
        }

        private string SelectedFolderPath
        {
            get
            {
                FolderOption opt = folderSelect.SelectedItem as FolderOption;
                return opt == null ? null : opt.Path;
            }
        }

        private SearchSort SelectedSort
        {
            get
            {
                SortOption opt = sortSelect.SelectedItem as SortOption;
                return opt == null ? SearchSort.Relevance : opt.Value;
            }
        }

        /// <summary>筛选条件变化后按当前关键词自动重搜（无关键词时不动作）。</summary>
        private void AutoSearch()
        {
            if (txtQuery.Text.Trim().Length == 0) return;
            StartSearch();
        }

        private void StartSearch()
        {
            string query = txtQuery.Text.Trim();
            if (query.Length == 0) return;
            if (services.IsBusy) { metaLabel.Text = "有任务正在进行，请稍候..."; return; }

            lastQuery = query;
            btnSearch.Text = "搜索中…";
            btnSearch.Enabled = false;
            metaLabel.Text = "搜索中...";
            string batchId = SelectedBatchId;
            string folder = SelectedFolderPath;
            SearchSort sort = SelectedSort;
            bool exact = chkExact.Checked;
            worker = new Thread(new ThreadStart(delegate { RunSearch(query, batchId, folder, sort, exact); }));
            worker.IsBackground = true;
            worker.Start();
        }

        private void RunSearch(string query, string batchId, string folder, SearchSort sort, bool exact)
        {
            try
            {
                var watch = Stopwatch.StartNew();
                IList<SearchResultItem> items = services.Index.Search(query, 500, batchId, sort, folder, exact);
                watch.Stop();
                // 摘要列：对前 N 条重读文件生成命中摘要（提取已限量，代价可控）
                if (items != null)
                {
                    int limit = Math.Min(items.Count, SnippetPrefetchCount);
                    for (int i = 0; i < limit; i++)
                    {
                        items[i].Snippet = SnippetBuilder.TryMake(services.Router, items[i].Path, query);
                    }
                }
                double ms = watch.Elapsed.TotalMilliseconds;
                Ui(delegate { FillResults(items, ms); });
            }
            catch (Exception ex)
            {
                string message = "搜索失败：" + ex.Message;
                Ui(delegate
                {
                    metaLabel.Text = message;
                    MessageBox.Show(FindForm(), message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                });
            }
            finally
            {
                Ui(delegate
                {
                    btnSearch.Text = "搜索";
                    btnSearch.Enabled = true;
                });
            }
        }

        private void FillResults(IList<SearchResultItem> items, double ms)
        {
            previewGeneration++; // 结果集变化：作废进行中的预览生成
            lvResults.BeginUpdate();
            try
            {
                lvResults.Items.Clear();
                if (items != null)
                {
                    foreach (SearchResultItem item in items)
                    {
                        var lvi = new ListViewItem(item.FileName);
                        lvi.SubItems.Add(item.FileType);
                        lvi.SubItems.Add(FormatSize(item.Size));
                        lvi.SubItems.Add(item.Modified == DateTime.MinValue ? "-" : item.Modified.ToString("yyyy-MM-dd HH:mm"));
                        lvi.SubItems.Add(item.Score.ToString("F2"));
                        lvi.SubItems.Add(item.Snippet ?? string.Empty);
                        lvi.SubItems.Add(item.Path);
                        lvi.Tag = item.Path;
                        lvResults.Items.Add(lvi);
                    }
                }
            }
            finally
            {
                lvResults.EndUpdate();
            }
            metaLabel.Text = (items == null || items.Count == 0)
                ? "没有匹配结果。"
                : string.Format("共 {0} 条结果（{1:F0} 毫秒）。双击打开文件，右键可打开所在文件夹，单击结果可预览命中内容。", items.Count, ms);
        }

        /// <summary>单选结果 → 预览框显示命中摘要并高亮关键词（列表无摘要时后台重读文件）。</summary>
        private void StartPreview()
        {
            previewGeneration++;
            int generation = previewGeneration;
            if (lvResults.SelectedItems.Count == 0)
            {
                preview.Text = string.Empty;
                return;
            }
            ListViewItem lvi = lvResults.SelectedItems[0];
            string path = lvi.Tag as string;
            if (string.IsNullOrEmpty(path))
            {
                preview.Text = string.Empty;
                return;
            }

            string cached = lvi.SubItems.Count > 5 ? lvi.SubItems[5].Text : null;
            if (!string.IsNullOrEmpty(cached))
            {
                RenderPreview(cached);
                return;
            }

            string query = lastQuery ?? string.Empty;
            Thread t = new Thread(new ThreadStart(delegate
            {
                string snippet = SnippetBuilder.TryMake(services.Router, path, query);
                Ui(delegate
                {
                    if (generation != previewGeneration) return; // 选择已变化，丢弃
                    RenderPreview(snippet);
                });
            }));
            t.IsBackground = true;
            t.Start();
        }

        private void RenderPreview(string snippet)
        {
            preview.Text = string.IsNullOrEmpty(snippet)
                ? "（未找到可显示的命中内容；文件可能已移动或为仅文件名索引）"
                : snippet;
            preview.ForeColor = string.IsNullOrEmpty(snippet) ? Theme.Muted : Theme.Text;

            // 高亮所有关键词命中（与摘要词提取规则一致；Find 默认不区分大小写）
            if (!string.IsNullOrEmpty(snippet))
            {
                List<string> terms = SnippetBuilder.ExtractTerms(lastQuery ?? string.Empty);
                foreach (string term in terms)
                {
                    if (term.Length == 0) continue;
                    int idx = 0;
                    while (idx < snippet.Length)
                    {
                        int found = preview.Find(term, idx, RichTextBoxFinds.NoHighlight);
                        if (found < 0) break;
                        preview.SelectionStart = found;
                        preview.SelectionLength = term.Length;
                        preview.SelectionBackColor = Theme.Highlight;
                        idx = found + term.Length;
                    }
                }
                preview.SelectionStart = 0;
                preview.SelectionLength = 0;
            }
        }

        private void OpenSelected(bool openFolder)
        {
            if (lvResults.SelectedItems.Count == 0) return;
            string path = lvResults.SelectedItems[0].Tag as string;
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (openFolder)
                {
                    if (System.IO.File.Exists(path))
                        Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    else if (System.IO.Directory.Exists(path))
                        Process.Start("explorer.exe", "\"" + path + "\"");
                }
                else
                {
                    Process.Start(path);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(), "无法打开：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void Ui(Action action)
        {
            try
            {
                if (IsHandleCreated) BeginInvoke(action);
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("F1") + " MB";
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("F2") + " GB";
        }

        private sealed class BatchOption
        {
            public readonly string Id;
            private readonly string label;

            public BatchOption(string id, string label)
            {
                Id = id;
                this.label = label;
            }

            public override string ToString() { return label; }
        }

        private sealed class FolderOption
        {
            /// <summary>null 表示"全部文件夹"。</summary>
            public readonly string Path;
            private readonly string label;

            public FolderOption(string path, string label)
            {
                Path = path;
                this.label = label;
            }

            public override string ToString() { return label; }
        }

        private sealed class SortOption
        {
            public readonly SearchSort Value;
            private readonly string label;

            public SortOption(SearchSort value, string label)
            {
                Value = value;
                this.label = label;
            }

            public override string ToString() { return label; }
        }
    }
}
