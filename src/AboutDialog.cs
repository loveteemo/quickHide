// AboutDialog.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace quickHide
{
    class AboutDialog : Form
    {
        readonly Label lblUpdate;
        readonly Button btnCheck, btnOpenPage;
        System.Net.WebClient dlClient;
        string pendingVer; // 有更新时 = 新版本号，此时“检查更新”按钮变身为“下载”
        bool downloading;

        public AboutDialog(TrayContext owner)
        {
            Text = "关于 quickHide";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;

            // 自适应纵向布局：内容自动撑开，底部按钮区固定留白，绝不贴边
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 8,
                BackColor = Theme.Bg,
                Padding = new Padding(26, 22, 26, 22),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));  // 标题
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));  // 副标题
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));  // 功能列表
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F)); // 弹性空白 + 更新信息
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));  // 权限说明
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));  // 作者
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));  // 版本哈希
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62)); // 按钮行（固定安全区）

            // ---- 标题行（图标 + 名称）----
            var head = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 0, 0, 6),
                BackColor = Theme.Bg,
            };
            var pic = new PictureBox
            {
                Image = Theme.AppIcon.ToBitmap(),
                SizeMode = PictureBoxSizeMode.Normal,
                Size = new Size(32, 32),
                Margin = new Padding(0, 2, 12, 0),
            };
            var title = new Label
            {
                Text = "quickHide " + Program.Version,
                AutoSize = true,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold),
                Margin = new Padding(0, 4, 0, 0),
            };
            head.Controls.Add(pic);
            head.Controls.Add(title);

            // ---- 副标题 ----
            var intro = new Label
            {
                Text = "摸鱼 / 游戏必备：一键隐藏、一键还原任何窗口",
                AutoSize = true,
                ForeColor = Theme.FgDim,
                Margin = new Padding(2, 0, 0, 14),
            };

            // ---- 功能列表 ----
            var features = new Label
            {
                Text =
                    "· 一键隐藏指定进程的全部窗口：DNF、抖音、音乐播放器……随便填\r\n" +
                    "· 隐藏时自动静音目标进程（还原时恢复原音量），防外放暴露\r\n" +
                    "· 隐藏期间自动补藏新弹出的窗口、静音新出现的音频\r\n" +
                    "· 双击进程行即可按 25%～100% 缩放窗口，输入 100% 或点还原恢复原大小\r\n" +
                    "· 独立缩放热键：隐藏键只隐藏、缩放键只缩放，互不干扰\r\n" +
                    "· 退出或崩溃后重启，自动还原窗口，绝不\"丢\"窗口",
                AutoSize = true,
                ForeColor = Theme.Fg,
                Margin = new Padding(2, 0, 0, 10),
            };

            // ---- 更新信息（平时隐藏，占用中间弹性区域）----
            lblUpdate = new Label
            {
                Text = "",
                AutoSize = false,
                Dock = DockStyle.Fill,
                ForeColor = Theme.Warn,
                Visible = false,
                Margin = new Padding(2, 6, 0, 6),
            };

            // ---- 权限说明 ----
            var note = new Label
            {
                Text = "需要管理员权限运行：游戏反作弊会屏蔽普通权限进程的窗口操作。",
                AutoSize = true,
                ForeColor = Theme.FgDim,
                Margin = new Padding(2, 8, 0, 0),
            };

            // ---- 作者 + 日志入口（反馈问题时附上 run.log）----
            var author = new Label
            {
                Text = "作者：teemo",
                AutoSize = true,
                ForeColor = Theme.FgDim,
                Margin = new Padding(2, 4, 0, 0),
            };
            var logLink = new LinkLabel
            {
                Text = "打开日志（反馈问题请附上 run.log）",
                AutoSize = true,
                LinkColor = Theme.Accent,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Cursor = Cursors.Hand,
                Margin = new Padding(16, 4, 0, 0),
            };
            logLink.LinkClicked += (s, e) =>
            {
                try
                {
                    if (!File.Exists(Program.RunLogPath)) Program.LogRun("（生成日志文件）");
                    Process.Start("explorer.exe", "/select,\"" + Program.RunLogPath + "\"");
                }
                catch { }
            };
            var authorRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0),
                BackColor = Theme.Bg,
            };
            authorRow.Controls.Add(author);
            authorRow.Controls.Add(logLink);

            // ---- 版本哈希（与发布页公布的 SHA256 比对校验，防冒牌包）----
            var hash = new Label
            {
                Text = "SHA256 " + ComputeSelfSha256(),
                AutoSize = true,
                ForeColor = Theme.FgDim,
                Font = new Font("Consolas", 8F),
                Margin = new Padding(2, 2, 0, 0),
            };

            // ---- 按钮行（右对齐，与底边保持安全距离）----
            var btnRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Dock = DockStyle.Fill,
                BackColor = Theme.Bg,
                Margin = new Padding(0, 10, 0, 0),
                Padding = new Padding(0),
            };
            var btnClose = Theme.MakeButton("关闭", false);
            btnClose.Click += (s, e) => Close();
            btnOpenPage = Theme.MakeButton("打开发布页", false);
            btnOpenPage.Visible = false;
            btnOpenPage.Click += (s, e) =>
            {
                try { Process.Start(Program.ReleasePageUrl); } catch { }
            };
            btnCheck = Theme.MakeButton("检查更新", false);
            btnCheck.Click += (s, e) =>
            {
                if (pendingVer != null && !downloading) StartDownload();
                else CheckUpdate();
            };
            var btnFeedback = Theme.MakeButton("反馈", false);
            btnFeedback.Click += (s, e) =>
            {
                try { Process.Start(Program.FeedbackUrl); }
                catch { MessageBox.Show(this, "请手动打开反馈地址：" + Program.FeedbackUrl, "quickHide", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            };
            var btnDonate = Theme.MakeButton("支持", true);
            btnDonate.Click += (s, e) =>
            {
                using (var dlg = new SponsorDialog())
                {
                    dlg.StartPosition = FormStartPosition.CenterParent;
                    dlg.ShowDialog(this);
                }
            };
            btnRow.Controls.Add(btnClose);
            btnRow.Controls.Add(btnOpenPage);
            btnRow.Controls.Add(btnCheck);
            btnRow.Controls.Add(btnDonate);
            btnRow.Controls.Add(btnFeedback);

            root.Controls.Add(head, 0, 0);
            root.Controls.Add(intro, 0, 1);
            root.Controls.Add(features, 0, 2);
            root.Controls.Add(lblUpdate, 0, 3);
            root.Controls.Add(note, 0, 4);
            root.Controls.Add(authorRow, 0, 5);
            root.Controls.Add(hash, 0, 6);
            root.Controls.Add(btnRow, 0, 7);

            Controls.Add(root);

            // 先按内容算一个合适的初始高度（宽度固定 520，高度自适应 + 底部留白）
            int contentH = head.PreferredSize.Height + 6
                         + intro.PreferredSize.Height + 14
                         + features.PreferredSize.Height + 10
                         + note.PreferredSize.Height + 8
                         + authorRow.PreferredSize.Height + 4
                         + hash.PreferredSize.Height + 2
                         + 62 + 44; // 按钮区 + 上下 padding
            ClientSize = new Size(520, Math.Max(300, contentH));
        }

        // 本程序 exe 的 SHA256（与发布页公布的哈希比对，校验是否官方原包）
        // 注意用程序集自身路径而非 Application.ExecutablePath：后者在某些宿主（如反射调试）下会指向宿主进程
        static string ComputeSelfSha256()
        {
            try
            {
                string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(exePath)) return "（无法计算）";
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var fs = File.OpenRead(exePath))
                {
                    var sb = new StringBuilder();
                    foreach (byte b in sha.ComputeHash(fs)) sb.Append(b.ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return "（无法计算）"; }
        }

        // 检查更新（异步，不阻塞界面）；有新版本时“检查更新”按钮变身为“下载”
        void CheckUpdate()
        {
            btnCheck.Enabled = false;
            btnCheck.Text = "检查中...";
            lblUpdate.Visible = false;
            btnOpenPage.Visible = false;

            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                string latestDate, latestNotes, failMsg;
                string latestVer = Program.FetchLatestVersion(out latestDate, out latestNotes, out failMsg);
                string officialSha = (Program.latestSha ?? "").Trim().ToLowerInvariant();
                string localSha = (ComputeSelfSha256() ?? "").ToLowerInvariant();

                try
                {
                    Invoke((Action)(() =>
                    {
                        btnOpenPage.Visible = false;
                        if (latestVer == null)
                        {
                            pendingVer = null;
                            btnCheck.Enabled = true;
                            btnCheck.Text = "检查更新";
                            lblUpdate.ForeColor = Theme.Warn;
                            lblUpdate.Text = failMsg ?? "后台暂无发布版本";
                            lblUpdate.Visible = true;
                            return;
                        }
                        if (Program.CompareVersion(latestVer, Program.Version) > 0)
                        {
                            lblUpdate.ForeColor = Theme.Warn;
                            string notesText = (latestNotes ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
                            string shaText = officialSha.Length == 64
                                ? "\r\n官方安装包 SHA256：" + officialSha
                                : "";
                            lblUpdate.Text = "发现新版本 v" + latestVer + "（" + latestDate + "）\r\n" + notesText + shaText;
                            lblUpdate.Visible = true;
                            btnOpenPage.Visible = true;
                            pendingVer = latestVer;
                            btnCheck.Enabled = true;
                            btnCheck.Text = "下载 v" + latestVer; // 按钮变身：再点一次直接下载并启动
                            // 内容变多时把窗口撑高，避免文字被裁切（只增不减）
                            int need = lblUpdate.GetPreferredSize(new Size(lblUpdate.Width, 0)).Height + 12;
                            if (need > lblUpdate.Height)
                                ClientSize = new Size(ClientSize.Width, ClientSize.Height + (need - lblUpdate.Height));
                        }
                        else
                        {
                            pendingVer = null;
                            btnCheck.Enabled = true;
                            btnCheck.Text = "检查更新";
                            lblUpdate.ForeColor = Theme.Ok;
                            string shaText = "";
                            if (officialSha.Length == 64)
                            {
                                if (localSha == officialSha)
                                    shaText = "\r\n官方 SHA256 校验：✓ 与当前程序一致（官方原包）";
                                else
                                    shaText = "\r\n⚠ 官方 SHA256 校验：与当前程序不一致，请从官方渠道重新下载！";
                            }
                            lblUpdate.Text = "当前已是最新版本（v" + Program.Version + "）" + shaText;
                            lblUpdate.Visible = true;
                        }
                    }));
                }
                catch { }
            });
        }

        // 下载新版本安装包（到运行目录，新实例启动时自动接管旧实例）
        void StartDownload()
        {
            string url = Program.latestFileUrl;
            if (string.IsNullOrEmpty(url))
            {
                MessageBox.Show(this, "发布信息里没有下载地址，请从发布页手动下载。", "quickHide",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string dest = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "quickHide-" + pendingVer + ".exe");
            downloading = true;
            btnCheck.Enabled = false;
            btnCheck.Text = "下载中 0%";
            lblUpdate.ForeColor = Theme.FgDim;
            lblUpdate.Text = "正在下载 v" + pendingVer + " ...";
            lblUpdate.Visible = true;

            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                dlClient = new System.Net.WebClient();
                dlClient.DownloadProgressChanged += (s, e) =>
                {
                    try { Invoke((Action)(() => { btnCheck.Text = "下载中 " + e.ProgressPercentage + "%"; })); } catch { }
                };
                dlClient.DownloadFileCompleted += (s, e) =>
                {
                    try { Invoke((Action)(() => DownloadDone(dest))); } catch { }
                };
                dlClient.DownloadFileAsync(new Uri(url), dest);
            }
            catch (Exception ex)
            {
                downloading = false;
                btnCheck.Enabled = true;
                btnCheck.Text = "下载 v" + pendingVer;
                MessageBox.Show(this, "下载失败：" + ex.Message, "quickHide",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // 下载完成：校验官方 SHA256 → 自动启动新版本（新实例启动即结束旧实例）
        void DownloadDone(string dest)
        {
            downloading = false;
            string officialSha = (Program.latestSha ?? "").Trim().ToLowerInvariant();
            bool shaOk = true;
            if (officialSha.Length == 64 && Sha256OfFile(dest) != officialSha) shaOk = false;
            if (!File.Exists(dest) || !shaOk)
            {
                try { File.Delete(dest); } catch { }
                btnCheck.Enabled = true;
                btnCheck.Text = "下载 v" + pendingVer;
                lblUpdate.ForeColor = Theme.Warn;
                lblUpdate.Text = "下载失败：安装包校验不通过（SHA256 不匹配），请重试或从发布页下载";
                return;
            }
            lblUpdate.ForeColor = Theme.Ok;
            lblUpdate.Text = "下载完成，正在启动新版本 v" + pendingVer + " ...";
            btnCheck.Text = "启动新版本";
            try
            {
                // UseShellExecute：requireAdministrator 安装包会走 UAC；新实例启动即接管（结束旧实例）
                Process.Start(new ProcessStartInfo(dest) { UseShellExecute = true });
                Close();
            }
            catch (Exception ex)
            {
                btnCheck.Enabled = true;
                lblUpdate.ForeColor = Theme.Warn;
                lblUpdate.Text = "自动启动未完成：" + ex.Message + "\r\n可手动运行下载好的 " + Path.GetFileName(dest);
            }
        }

        static string Sha256OfFile(string path)
        {
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var fs = File.OpenRead(path))
                {
                    var sb = new StringBuilder();
                    foreach (byte b in sha.ComputeHash(fs)) sb.Append(b.ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }


        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Win32.EnableDarkTitleBar(Handle);
        }

        // 打开关于页即自动检查更新：有新版本时按钮直接变“下载”，不用再手动点
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Win32.EnableDarkTitleBar(Handle);
            CheckUpdate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            try { if (dlClient != null) dlClient.CancelAsync(); } catch { }
        }
    }

    // ---------- 支持弹窗 ----------
}
