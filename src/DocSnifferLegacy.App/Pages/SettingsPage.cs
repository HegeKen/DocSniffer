using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using DocSnifferLegacy.Core.Index;

namespace DocSnifferLegacy.App.Pages
{
    /// <summary>
    /// 设置页：自定义索引存储位置（应用即生效），以及把现有索引迁移到新位置。
    /// 批次记录（batches.xml）仍保存在程序设置目录，不随索引迁移。
    /// </summary>
    internal sealed class SettingsPage : Panel
    {
        private readonly AppServices services;
        private readonly BatchesPage batchesPage;

        private TextBox txtPath;
        private Button btnBrowse;
        private Button btnApply;
        private Button btnMigrate;
        private Button btnReset;
        private Button btnOpen;
        private Label msgLabel;

        public event Action IndexLocationChanged;

        public SettingsPage(AppServices services, BatchesPage batchesPage)
        {
            this.services = services;
            this.batchesPage = batchesPage;
            Dock = DockStyle.Fill;
            BackColor = Theme.Panel;
            Padding = new Padding(16);
            // 上方为固定的存储位置卡片，剩余空间全部留给批次表格（单一滚动源：表格自身）
            AutoScroll = false;
            BuildUi();
            txtPath.Text = services.Index.IndexPath;
        }

        private void BuildUi()
        {
            var title = Theme.SectionTitle("设置");
            title.Dock = DockStyle.Top;
            title.Height = 32;

            // ---- 索引存储位置卡片 ----
            var card = Theme.BorderedPanel();
            card.Dock = DockStyle.Top;
            card.Height = 172;
            card.Padding = new Padding(16, 14, 16, 14);

            var cardTitle = new Label
            {
                Text = "索引存储位置",
                Font = new Font(Theme.Body.FontFamily, 11F, FontStyle.Bold),
                ForeColor = Theme.Text,
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = 22
            };
            var hint1 = Theme.Hint("索引数据（Lucene）保存在此目录，扫描时会自动排除该目录；更改位置后立即生效。");
            hint1.Dock = DockStyle.Top;
            hint1.Height = 20;

            var pathRow = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = Theme.Panel };
            txtPath = Theme.Input();
            btnBrowse = Theme.NormalButton("浏览...");
            btnBrowse.Width = 78;
            btnBrowse.Click += delegate { BrowseFolder(); };
            pathRow.Controls.Add(txtPath);
            pathRow.Controls.Add(btnBrowse);
            pathRow.Resize += delegate
            {
                int w = pathRow.ClientSize.Width;
                btnBrowse.Location = new Point(w - 78, 2);
                txtPath.SetBounds(0, 2, w - 78 - 8, 28);
            };

            var btnRow = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 0) };
            btnApply = Theme.PrimaryButton("应用此位置");
            btnApply.Width = 96;
            btnApply.Click += delegate { ApplyLocation(); };
            btnMigrate = Theme.NormalButton("迁移现有索引");
            btnMigrate.Width = 120;
            btnMigrate.Click += delegate { Migrate(); };
            btnReset = Theme.NormalButton("恢复默认位置");
            btnReset.Width = 104;
            btnReset.Click += delegate { ResetDefault(); };
            btnOpen = Theme.NormalButton("打开目录");
            btnOpen.Width = 88;
            btnOpen.Click += delegate { OpenCurrentFolder(); };
            btnRow.Controls.Add(btnApply);
            btnRow.Controls.Add(btnMigrate);
            btnRow.Controls.Add(btnReset);
            btnRow.Controls.Add(btnOpen);
            btnRow.Resize += delegate
            {
                btnApply.Location = new Point(0, 4);
                btnMigrate.Location = new Point(104, 4);
                btnReset.Location = new Point(232, 4);
                btnOpen.Location = new Point(344, 4);
            };

            msgLabel = new Label
            {
                Text = "",
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = 20
            };

            // Dock=Top 后加入的更靠外（上），加入顺序与 ScanPage 保持一致
            card.Controls.Add(msgLabel);
            card.Controls.Add(btnRow);
            card.Controls.Add(pathRow);
            card.Controls.Add(hint1);
            card.Controls.Add(cardTitle);

            // ---- 说明卡片 ----
            var helpCard = Theme.BorderedPanel();
            helpCard.Dock = DockStyle.Top;
            helpCard.Height = 96;
            helpCard.Padding = new Padding(14);
            var helpText = new Label
            {
                Dock = DockStyle.Fill,
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                AutoSize = false,
                Text =
                    "说明：" + Environment.NewLine +
                    "• “应用此位置”仅切换存储目录，不会移动已有索引数据；若目标目录已包含索引文件，将直接使用该索引。" + Environment.NewLine +
                    "• “迁移现有索引”会把当前索引的全部文件移动到所选空目录（支持跨磁盘），完成后删除旧目录。" + Environment.NewLine +
                    "• 批次记录（批次名称、导入目录）保存在程序设置目录，不随索引迁移。"
            };
            helpCard.Controls.Add(helpText);

            var batchesTitle = Theme.SectionTitle("索引管理");
            batchesTitle.Dock = DockStyle.Top;
            batchesTitle.Height = 32;

            // Dock=Fill 最先加入；此后自上而下：索引管理标题 → 说明卡片 → 存储位置卡片 → 页面标题
            Controls.Add(batchesPage);
            Controls.Add(batchesTitle);
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = Theme.Panel });
            Controls.Add(helpCard);
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = Theme.Panel });
            Controls.Add(card);
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = Theme.Panel });
            Controls.Add(title);
        }

        private void BrowseFolder()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.ShowNewFolderButton = true;
                dialog.Description = "选择索引存储目录";
                string current = txtPath.Text.Trim();
                if (Directory.Exists(current)) dialog.SelectedPath = current;
                if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
                {
                    txtPath.Text = dialog.SelectedPath;
                    ShowMessage("", Theme.Muted);
                }
            }
        }

        /// <summary>校验输入并规范化为绝对路径；失败时 error 为提示文案。</summary>
        private bool TryGetTarget(out string error, out string target)
        {
            error = null;
            target = null;
            string input = txtPath.Text.Trim();
            if (input.Length == 0)
            {
                error = "请输入或选择索引存储目录。";
                return false;
            }
            string full;
            try
            {
                full = Path.GetFullPath(input);
            }
            catch (Exception)
            {
                error = "索引目录路径无效，请检查后重试。";
                return false;
            }
            if (!Path.IsPathRooted(full))
            {
                error = "请使用绝对路径作为索引存储目录。";
                return false;
            }
            string root = Path.GetPathRoot(full) ?? string.Empty;
            if (string.Equals(full.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                error = "请选择具体文件夹，不要直接使用驱动器根目录。";
                return false;
            }
            string current;
            try { current = Path.GetFullPath(services.Index.IndexPath); }
            catch (Exception) { current = services.Index.IndexPath; }
            if (IsWithin(full, current) || IsWithin(current, full))
            {
                error = "新位置不能与当前索引目录互相嵌套，请另选目录。";
                return false;
            }
            target = full;
            return true;
        }

        private static bool IsWithin(string child, string parent)
        {
            string c = child.TrimEnd('\\', '/');
            string p = parent.TrimEnd('\\', '/');
            return !string.Equals(c, p, StringComparison.OrdinalIgnoreCase)
                && c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SamePath(string a, string b)
        {
            return string.Equals(
                Path.GetFullPath(a).TrimEnd('\\', '/'),
                Path.GetFullPath(b).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool LooksLikeIndex(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return false;
                if (File.Exists(Path.Combine(dir, "segments.gen"))) return true;
                foreach (string f in Directory.GetFiles(dir, "segments_*"))
                {
                    return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>仅切换存储位置，不搬移数据。</summary>
        private void ApplyLocation()
        {
            string error;
            string target;
            if (!TryGetTarget(out error, out target))
            {
                ShowMessage(error, Theme.Danger);
                return;
            }
            if (SamePath(target, services.Index.IndexPath))
            {
                ShowMessage("当前索引已在该位置，无需更改。", Theme.Muted);
                return;
            }
            if (services.IsBusy)
            {
                ShowMessage("有扫描或索引任务正在进行，请完成后再更改存储位置。", Theme.Danger);
                return;
            }

            bool hasFiles = false;
            if (Directory.Exists(target))
            {
                try
                {
                    hasFiles = Directory.GetFiles(target).Length + Directory.GetDirectories(target).Length > 0;
                }
                catch (Exception ex)
                {
                    ShowMessage("无法访问目标目录：" + ex.Message, Theme.Danger);
                    return;
                }
            }
            if (hasFiles && !LooksLikeIndex(target))
            {
                DialogResult r = MessageBox.Show(FindForm(),
                    "目标目录非空且不包含现有索引，仍要将其作为索引存储目录吗？",
                    "确认", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (r != DialogResult.OK) return;
            }

            string oldPath = services.Index.IndexPath;
            try
            {
                Directory.CreateDirectory(target);
                services.Settings.IndexDirectory = target;
                services.Settings.Save();
                services.ReplaceIndex(target);
            }
            catch (Exception ex)
            {
                AppLog.Error("切换索引位置失败 target=" + target, ex);
                ShowMessage("切换索引位置失败：" + ex.Message, Theme.Danger);
                return;
            }
            AppLog.Info("索引存储位置切换：" + oldPath + " -> " + target);
            txtPath.Text = target;
            ShowMessage("已切换索引存储位置并立即生效；旧目录中的索引数据未移动。", Theme.Ok);
            RaiseChanged();
        }

        /// <summary>把当前索引目录整体移动到所选空目录，并切换到新位置。</summary>
        private void Migrate()
        {
            string error;
            string target;
            if (!TryGetTarget(out error, out target))
            {
                ShowMessage(error, Theme.Danger);
                return;
            }
            string current;
            try { current = Path.GetFullPath(services.Index.IndexPath); }
            catch (Exception) { current = services.Index.IndexPath; }
            if (SamePath(target, current))
            {
                ShowMessage("目标位置与当前位置相同，无需迁移。", Theme.Muted);
                return;
            }
            if (services.IsBusy)
            {
                ShowMessage("有扫描或索引任务正在进行，请完成后再迁移。", Theme.Danger);
                return;
            }

            long oldCount = 0;
            bool oldExists = Directory.Exists(current);
            if (oldExists)
            {
                try
                {
                    oldCount = Directory.GetFiles(current, "*", SearchOption.AllDirectories).Length;
                }
                catch (Exception ex)
                {
                    ShowMessage("无法读取当前索引目录：" + ex.Message, Theme.Danger);
                    return;
                }
            }

            bool targetEmpty = true;
            if (Directory.Exists(target))
            {
                try
                {
                    targetEmpty = Directory.GetFiles(target).Length + Directory.GetDirectories(target).Length == 0;
                }
                catch (Exception ex)
                {
                    ShowMessage("无法访问目标目录：" + ex.Message, Theme.Danger);
                    return;
                }
            }
            if (!targetEmpty)
            {
                ShowMessage("为避免覆盖数据，请选择空目录（或尚不存在的目录）作为迁移目标。", Theme.Danger);
                return;
            }

            if (oldCount == 0)
            {
                DialogResult r0 = MessageBox.Show(FindForm(),
                    "当前位置没有可迁移的索引文件，直接将存储位置切换到新目录吗？",
                    "确认", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (r0 != DialogResult.OK) return;
                try
                {
                    Directory.CreateDirectory(target);
                    services.Settings.IndexDirectory = target;
                    services.Settings.Save();
                    services.ReplaceIndex(target);
                    if (oldExists)
                    {
                        try { Directory.Delete(current, false); } catch (Exception) { }
                    }
                }
                catch (Exception ex)
                {
                    ShowMessage("切换索引位置失败：" + ex.Message, Theme.Danger);
                    return;
                }
                txtPath.Text = target;
                ShowMessage("已切换索引存储位置并立即生效。", Theme.Ok);
                RaiseChanged();
                return;
            }

            DialogResult r = MessageBox.Show(FindForm(),
                "将把 " + oldCount + " 个索引文件：" + Environment.NewLine +
                current + Environment.NewLine + "移动到：" + Environment.NewLine + target +
                Environment.NewLine + Environment.NewLine +
                "迁移完成后旧目录将被删除，期间无法搜索或扫描。确定继续？",
                "确认迁移", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (r != DialogResult.OK) return;

            if (!services.TryBeginWork())
            {
                ShowMessage("有扫描或索引任务正在进行，请完成后再迁移。", Theme.Danger);
                return;
            }

            SetBusy(true);
            ShowMessage("正在迁移索引，请勿关闭程序...", Theme.Primary);
            string oldPath = current;
            string newPath = target;
            Thread worker = new Thread(new ThreadStart(delegate { RunMigrate(oldPath, newPath); }));
            worker.IsBackground = true;
            worker.Start();
        }

        private void RunMigrate(string oldPath, string newPath)
        {
            bool switched = false;
            try
            {
                // 先释放旧索引的文件句柄（释放后并发读操作安全返回空），再搬移文件
                LuceneIndexService old = services.Index;
                old.Dispose();

                Directory.CreateDirectory(newPath);
                int moved = 0;
                MoveTree(oldPath, newPath, ref moved);

                services.Settings.IndexDirectory = newPath;
                services.Settings.Save();
                services.ReplaceIndex(newPath);
                switched = true;
                AppLog.Info("索引迁移完成：" + oldPath + " -> " + newPath + "，文件数=" + moved);

                Ui(delegate
                {
                    txtPath.Text = newPath;
                    ShowMessage("迁移完成，共移动 " + moved + " 个文件，新位置已立即生效。", Theme.Ok);
                    RaiseChanged();
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("索引迁移失败：" + oldPath + " -> " + newPath, ex);
                if (!switched)
                {
                    try { services.ReplaceIndex(oldPath); } catch (Exception) { }
                }
                string message = "迁移失败：" + ex.Message + Environment.NewLine
                    + "已尝试重新打开原索引目录；目标目录中可能残留部分文件，请检查后再重试。";
                Ui(delegate
                {
                    ShowMessage(message, Theme.Danger);
                    MessageBox.Show(FindForm(), message, "迁移失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    try { txtPath.Text = services.Index.IndexPath; } catch (Exception) { }
                });
            }
            finally
            {
                services.EndWork();
                Ui(delegate { SetBusy(false); });
            }
        }

        /// <summary>递归把 src 下的全部内容移动到 dst，完成后删除 src 本身。</summary>
        private static void MoveTree(string src, string dst, ref int moved)
        {
            Directory.CreateDirectory(dst);
            foreach (string file in Directory.GetFiles(src))
            {
                string dstFile = Path.Combine(dst, Path.GetFileName(file));
                try
                {
                    File.Move(file, dstFile);
                }
                catch (IOException)
                {
                    // .NET Framework 的 File.Move 不支持跨磁盘卷，退化为复制后删除
                    File.Copy(file, dstFile, false);
                    File.Delete(file);
                }
                moved++;
            }
            foreach (string dir in Directory.GetDirectories(src))
            {
                MoveTree(dir, Path.Combine(dst, Path.GetFileName(dir)), ref moved);
            }
            Directory.Delete(src, true);
        }

        private void ResetDefault()
        {
            txtPath.Text = AppSettings.DefaultIndexPath;
            ShowMessage("已填入默认位置，点击“应用此位置”或“迁移现有索引”使其生效。", Theme.Muted);
        }

        private void OpenCurrentFolder()
        {
            try
            {
                ShellHelper.OpenFolder(services.Index.IndexPath);
            }
            catch (Exception ex)
            {
                ShowMessage("无法打开目录：" + ex.Message, Theme.Danger);
            }
        }

        private void ShowMessage(string text, Color color)
        {
            msgLabel.ForeColor = color;
            msgLabel.Text = text;
        }

        private void SetBusy(bool busy)
        {
            txtPath.Enabled = !busy;
            btnBrowse.Enabled = !busy;
            btnApply.Enabled = !busy;
            btnMigrate.Enabled = !busy;
            btnReset.Enabled = !busy;
            btnOpen.Enabled = !busy;
        }

        private void RaiseChanged()
        {
            Action h = IndexLocationChanged;
            if (h != null) h();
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
    }
}
