using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Detection.Core;
using Detection.Orchestration;

namespace Detection.App
{
    /// <summary>
    /// 跳线维护页签。界面分两区：
    /// <list type="bullet">
    /// <item>用户区：只有「检查」「注册」两个业务动作。注册范围可选全部（新建台账）或单个 OUT 口（部分更换）。</item>
    /// <item>开发区：原始帧采集（落 route_XX/frame_XXX.bin + manifest.csv + meta.txt）与特征参数，改动只在新建台账时生效。</item>
    /// </list>
    /// 模型是「跳线库 + 工况表」两级：跳线是工件，注册一次即分配编号
    /// （J-日期戳+当日序号，如 J-26111301）并保留特征值，可累积多次注册的模板；
    /// 工况表只记录当前 1~8 口各装哪一根。检查时拿实测向量与整个库比对，
    /// 因此部分更换、跨口换线和未注册的新跳线都能被直接指出。
    /// 特征只取远端峰之前的跳线段，位于 8×8 输出连接器下游，与输入通道和 DUT 内部路径无关。
    /// 注册与检查必须使用同一套特征参数：一律复用台账里的参数快照，
    /// 只有判定阈值（相似度下限、裕量下限）在检查时取界面当前值。
    /// </summary>
    internal sealed class JumperMaintenancePanel : UserControl
    {
        // 与 MainForm 统一的配色（此处独立定义，避免与主界面耦合）
        static readonly Color PageBack = Color.FromArgb(243, 245, 248);
        static readonly Color CardBack = Color.White;
        static readonly Color BorderColor = Color.FromArgb(219, 224, 231);
        static readonly Color Accent = Color.FromArgb(24, 90, 188);
        static readonly Color AccentDown = Color.FromArgb(18, 72, 152);
        static readonly Color TextMain = Color.FromArgb(33, 37, 41);
        static readonly Color TextMuted = Color.FromArgb(106, 114, 125);
        static readonly Color Danger = Color.FromArgb(190, 45, 45);
        static readonly Color Success = Color.FromArgb(22, 130, 93);
        static readonly Color Warn = Color.FromArgb(176, 116, 18);

        const int Rows = 8;
        const int Cols = 10;

        readonly TextBox _pitch = Input("0.000185", 80);
        readonly TextBox _anchorLo = Input("10.400", 64);
        readonly TextBox _anchorHi = Input("12.900", 64);
        readonly TextBox _back = Input("0.900", 60);
        readonly TextBox _guard = Input("0.080", 60);
        readonly TextBox _minSim = Input("0.20", 52);
        readonly TextBox _minMargin = Input("0.10", 52);
        readonly ComboBox _portScope = ScopeBox();
        readonly TextBox _label = Input(string.Empty, 160);
        readonly NumericUpDown _input = new NumericUpDown
        {
            Minimum = 1, Maximum = 8, Value = 1, Width = 48, BorderStyle = BorderStyle.FixedSingle
        };
        readonly NumericUpDown _frames = new NumericUpDown
        {
            Minimum = 1, Maximum = 64, Value = 8, Width = 48, BorderStyle = BorderStyle.FixedSingle
        };
        readonly TextBox _rawDir = Input(string.Empty, 240);
        readonly CheckBox _pollInputs = new CheckBox
        {
            Text = "输入轮询（8×8=64 路）",
            AutoSize = true,
            ForeColor = TextMuted,
            Font = new Font("Microsoft YaHei", 9F),
            Margin = new Padding(0, 7, 14, 0)
        };

        readonly Button _check = PrimaryButton("检查", 76);
        readonly Button _register = SecondaryButton("注册", 76);
        readonly Button _load = SecondaryButton("载入台账", 96);
        readonly Button _export = SecondaryButton("导出检查", 96);
        readonly Button _browse = SecondaryButton("浏览…", 72);
        readonly Button _rawCapture = SecondaryButton("采集原始帧", 112);
        readonly Label _status = new Label { AutoSize = true, ForeColor = TextMuted, Margin = new Padding(28, 2, 0, 0) };
        readonly Label _bindingInfo = new Label { AutoSize = true, ForeColor = TextMuted, Margin = new Padding(4, 0, 0, 0) };
        readonly DataGridView _grid = new DataGridView();

        JumperBinding _binding;
        string _bindingPath;
        JumperCheckRow[] _lastCheck;
        CancellationTokenSource _cts;

        /// <summary>由主界面同步的连接参数。</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Host { get; set; } = "192.168.2.26";
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Com1x8 { get; set; } = "COM4";
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Com8x8 { get; set; } = "COM3";

        public JumperMaintenancePanel()
        {
            Dock = DockStyle.Fill;
            BackColor = PageBack;
            Font = new Font("Microsoft YaHei", 9F);

            var userCard = BuildUserCard();
            var devCard = BuildDevCard();
            var infoCard = BuildInfoCard();
            var gridHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = PageBack,
                Padding = new Padding(16, 4, 16, 8)
            };
            BuildGrid();
            gridHost.Controls.Add(_grid);

            Controls.Add(gridHost);
            Controls.Add(devCard);
            Controls.Add(infoCard);
            Controls.Add(userCard);

            _register.Click += (s, e) => StartRegister();
            _check.Click += (s, e) => StartCheck();
            _load.Click += (s, e) => LoadBinding();
            _export.Click += (s, e) => ExportCheck();
            _browse.Click += (s, e) => BrowseRawDir();
            _rawCapture.Click += (s, e) => StartRawCapture();
            _export.Enabled = false;
            _bindingInfo.Text = "台账：未载入";
            _rawDir.Text = DefaultRawDir();
            _pollInputs.CheckedChanged += (s, e) => _input.Enabled = !_pollInputs.Checked;
            SetStatus("就绪：首次用「注册-全部」建库；日常点「检查」；开发区可采集原始帧用于建数据集", TextMuted);

            // 重开程序后自动接上最近一次注册的台账，日常检查不必再选文件或重新注册
            TryLoadRecentBinding(true);
        }

        // ---------------- 布局 ----------------

        /// <summary>用户区：只放日常业务动作（检查 / 注册）。参数一行、动作一行，避免窄窗口截断。</summary>
        Panel BuildUserCard()
        {
            var paramRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = CardBack
            };
            paramRow.Controls.Add(FieldLabel("注册范围"));
            paramRow.Controls.Add(_portScope);
            paramRow.Controls.Add(FieldLabel("备注", 16));
            paramRow.Controls.Add(_label);
            paramRow.Controls.Add(FieldLabel("相似度下限", 16));
            paramRow.Controls.Add(_minSim);
            paramRow.Controls.Add(FieldLabel("裕量下限", 16));
            paramRow.Controls.Add(_minMargin);

            var actionRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = CardBack
            };
            actionRow.Controls.Add(_check);
            actionRow.Controls.Add(_register);
            actionRow.Controls.Add(_load);
            actionRow.Controls.Add(_export);

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = CardBack
            };
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            table.Controls.Add(paramRow, 0, 0);
            table.Controls.Add(actionRow, 0, 1);
            return Card(table, 96);
        }

        /// <summary>开发区：原始帧采集与特征参数，放页面底部并用浅灰底与业务区区分。</summary>
        Panel BuildDevCard()
        {
            Color devBack = Color.FromArgb(248, 250, 253);

            var row1 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = devBack };
            var title = new Label
            {
                Text = "开发采集",
                AutoSize = true,
                ForeColor = Accent,
                Font = new Font("Microsoft YaHei", 9F, FontStyle.Bold),
                Margin = new Padding(0, 8, 10, 0)
            };
            row1.Controls.Add(title);
            row1.Controls.Add(FieldLabel("原始帧保存目录"));
            row1.Controls.Add(_rawDir);
            row1.Controls.Add(_browse);
            row1.Controls.Add(FieldLabel("输入通道 IN", 14));
            row1.Controls.Add(_input);
            row1.Controls.Add(FieldLabel("每口帧数", 14));
            row1.Controls.Add(_frames);
            row1.Controls.Add(Spacer(10));
            row1.Controls.Add(_rawCapture);

            var row2 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = devBack };
            row2.Controls.Add(_pollInputs);
            row2.Controls.Add(FieldLabel("特征参数（仅新建台账时生效）"));
            row2.Controls.Add(FieldLabel("行→米", 14));
            row2.Controls.Add(_pitch);
            row2.Controls.Add(FieldLabel("锚定下限(m)", 14));
            row2.Controls.Add(_anchorLo);
            row2.Controls.Add(FieldLabel("锚定上限(m)", 14));
            row2.Controls.Add(_anchorHi);
            row2.Controls.Add(FieldLabel("段长(m)", 14));
            row2.Controls.Add(_back);
            row2.Controls.Add(FieldLabel("保护带(m)", 14));
            row2.Controls.Add(_guard);

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = devBack
            };
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            table.Controls.Add(row1, 0, 0);
            table.Controls.Add(row2, 0, 1);
            return Card(table, 96, DockStyle.Bottom, devBack);
        }

        Panel BuildInfoCard()
        {
            var row = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = CardBack
            };
            row.Controls.Add(_bindingInfo);
            row.Controls.Add(_status);
            return Card(row, 44);
        }

        Panel Card(Control content, int innerHeight, DockStyle dock = DockStyle.Top, Color? back = null)
        {
            Color cardBack = back ?? CardBack;
            var holder = new Panel
            {
                Dock = dock,
                Height = innerHeight + 16,
                BackColor = PageBack,
                Padding = new Padding(16, 8, 16, 8)
            };
            var card = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = cardBack,
                Padding = new Padding(14, 8, 14, 8)
            };
            card.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                }
            };
            card.Controls.Add(content);
            holder.Controls.Add(card);
            return holder;
        }

        static Label FieldLabel(string text, int leftPad = 0)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = TextMuted,
                Font = new Font("Microsoft YaHei", 9F),
                Margin = new Padding(leftPad, 8, 6, 0)
            };
        }

        static Control Spacer(int width)
        {
            return new Panel { Width = width, Height = 1, BackColor = CardBack };
        }

        static TextBox Input(string text, int width)
        {
            return new TextBox
            {
                Text = text,
                Width = width,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 9.5F),
                ForeColor = TextMain,
                Margin = new Padding(0, 5, 0, 0)
            };
        }

        static Button PrimaryButton(string text, int width)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(width, 30),
                Padding = new Padding(8, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Accent,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei", 9F, FontStyle.Bold),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
                Margin = new Padding(0, 4, 8, 0)
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = AccentDown;
            return button;
        }

        static Button SecondaryButton(string text, int width)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(width, 30),
                Padding = new Padding(8, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = CardBack,
                ForeColor = Accent,
                Font = new Font("Microsoft YaHei", 9F),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
                Margin = new Padding(0, 4, 8, 0)
            };
            button.FlatAppearance.BorderColor = BorderColor;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 243, 251);
            return button;
        }

        /// <summary>OUT 口范围选择：0 = 全部，1~8 = 单个口。</summary>
        static ComboBox ScopeBox()
        {
            var box = new ComboBox
            {
                Width = 76,
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei", 9F),
                Margin = new Padding(0, 5, 0, 0)
            };
            box.Items.Add("全部");
            for (int port = 1; port <= 8; port++) box.Items.Add("OUT" + port);
            box.SelectedIndex = 0;
            return box;
        }

        static int SelectedPort(ComboBox box)
        {
            return box.SelectedIndex <= 0 ? 0 : box.SelectedIndex;
        }

        void BuildGrid()
        {
            _grid.Dock = DockStyle.Fill;
            _grid.ReadOnly = true;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.BorderStyle = BorderStyle.None;
            _grid.BackgroundColor = CardBack;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.GridColor = Color.FromArgb(230, 234, 240);
            _grid.EnableHeadersVisualStyles = false;
            _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            _grid.MultiSelect = false;
            _grid.Font = new Font("Microsoft YaHei", 8.5F);
            _grid.RowTemplate.Height = 28;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.ColumnHeadersHeight = 46;
            _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = CardBack,
                ForeColor = Color.FromArgb(52, 64, 84),
                Font = new Font("Microsoft YaHei", 8.5F, FontStyle.Bold),
                Alignment = DataGridViewContentAlignment.MiddleCenter
            };
            _grid.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = CardBack,
                ForeColor = TextMain,
                SelectionBackColor = Color.FromArgb(219, 233, 251),
                SelectionForeColor = TextMain,
                Alignment = DataGridViewContentAlignment.MiddleCenter
            };

            string[] headers =
            {
                "OUT\n端口", "跳线", "远端\n位置(m)", "采集", "重复性",
                "本口\n相似度", "最像\n跳线", "最佳\n相似度", "领先\n裕量", "结论"
            };
            float[] weights = { 58, 96, 78, 66, 66, 72, 104, 70, 62, 150 };
            for (int i = 0; i < Cols; i++)
            {
                _grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = headers[i],
                    FillWeight = weights[i],
                    MinimumWidth = 60,
                    SortMode = DataGridViewColumnSortMode.NotSortable
                });
            }
            for (int i = 0; i < Rows; i++)
            {
                int index = _grid.Rows.Add();
                _grid.Rows[index].Cells[0].Value = (i + 1).ToString(CultureInfo.InvariantCulture);
                _grid.Rows[index].Cells[3].Value = "—";
                _grid.Rows[index].Cells[9].Value = "—";
            }
            _grid.Columns[9].DefaultCellStyle.Font = new Font("Microsoft YaHei", 8.5F, FontStyle.Bold);
        }

        // ---------------- 注册 ----------------

        /// <summary>注册：范围「全部」= 新建台账；单个 OUT 口 = 只登记这一口（部分更换）。</summary>
        void StartRegister()
        {
            int port = SelectedPort(_portScope);
            if (port == 0) StartRegisterAll();
            else StartRegisterOne(port);
        }

        /// <summary>单口注册：已有台账时沿用其参数与库，只测这一口；没有台账则新建一份。</summary>
        void StartRegisterOne(int port)
        {
            JumperFingerprintConfig config;
            if (!TryResolveConfig(out config)) return;

            if (_binding == null)
            {
                using (var dialog = new SaveFileDialog
                {
                    Filter = "跳线台账|*.txt",
                    FileName = "jumper_ledger_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"
                })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    _bindingPath = dialog.FileName;
                }
                _binding = new JumperBinding
                {
                    CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    Config = config.Clone()
                };
                UpdateBindingInfo();
            }

            _lastCheck = null;
            BeginWork("注册 OUT" + port + "…");

            Task.Run(() =>
            {
                try
                {
                    JumperMeasurement measurement;
                    using (JumperMaintenanceRunner runner = JumperMaintenanceRunner.Create(Host, Com1x8, Com8x8))
                    {
                        measurement = runner.MeasurePort(config, port,
                            (p, text) => Report(p, text), _cts.Token);
                    }
                    Post(() => FinishRegisterOne(measurement));
                }
                catch (OperationCanceledException)
                {
                    SetStatus("已取消", Danger);
                }
                catch (Exception ex)
                {
                    SetStatus("注册失败：" + ex.Message, Danger);
                }
                finally
                {
                    Post(EndWork);
                }
            });
        }

        void FinishRegisterOne(JumperMeasurement measurement)
        {
            int port = measurement.Port;
            if (measurement.Vector == null)
            {
                ShowRow(port, null, double.NaN, double.NaN, double.NaN,
                    null, double.NaN, double.NaN, "无有效帧", Warn);
                SetStatus("OUT" + port + " 无有效帧：请检查光路是否切通，或提高每口帧数", Danger);
                return;
            }

            string target = ChooseRegistration(measurement);
            string id;
            if (target == null)
            {
                JumperRecord created = _binding.Register(measurement,
                    string.IsNullOrWhiteSpace(_label.Text) ? null : _label.Text.Trim());
                id = created.Id;
                _label.Text = string.Empty;
            }
            else
            {
                _binding.AppendSample(target, measurement);
                id = target;
            }

            SaveBinding();
            RefreshRows("已登记");
            ShowRow(port, Describe(id), measurement.FarM, measurement.Repeatability, double.NaN,
                null, double.NaN, double.NaN, target == null ? "新注册 " + id : "已追加模板", Success);
            _grid.Rows[port - 1].Cells[3].Value = measurement.Samples.ToString(CultureInfo.InvariantCulture)
                + "/" + _binding.Config.Frames.ToString(CultureInfo.InvariantCulture) + " 帧";
            SetStatus(string.Format(CultureInfo.InvariantCulture,
                "OUT{0} 已登记为 {1}（库 {2} 根 / 已安装 {3} 根），模板数 {4}",
                port, id, _binding.Registry.Count, InstalledCount(), SampleCount(id)), Success);
        }

        /// <summary>
        /// 决定这次提取登记到哪根跳线：本口原来那根仍像就默认追加；
        /// 否则若最像库里某根且达到阈值，询问是否作为它的新模板；都不满足则新建。
        /// </summary>
        string ChooseRegistration(JumperMeasurement measurement)
        {
            if (_binding.Registry.Count == 0) return null;

            string installed = _binding.InstalledAt(measurement.Port);
            if (installed != null)
            {
                JumperRecord own = _binding.FindRecord(installed);
                double s = own == null ? double.NaN : own.Similarity(measurement.Vector, _binding.Config.MaxShift);
                if (!double.IsNaN(s) && s >= _binding.Config.MinSimilarity) return installed;
            }

            JumperRecord best = null;
            double bestSim = double.NaN;
            foreach (JumperRecord record in _binding.Registry)
            {
                double s = record.Similarity(measurement.Vector, _binding.Config.MaxShift);
                if (double.IsNaN(s)) continue;
                if (best == null || s > bestSim)
                {
                    best = record;
                    bestSim = s;
                }
            }
            if (best == null || bestSim < _binding.Config.MinSimilarity) return null;

            int at = _binding.PortOf(best.Id);
            string where = at > 0 ? "当前在 OUT" + at : "当前未安装";
            DialogResult answer = MessageBox.Show(this,
                "本次测到的跳线与 " + best.Id + " 最相似（" + bestSim.ToString("F2", CultureInfo.InvariantCulture) + "，" + where + "）。\n\n" +
                "选「是」：把这根线登记为 " + best.Id + "，并追加一个模板（适用于同一根线重新插拔或换口）。\n" +
                "选「否」：当作新跳线，自动分配新编号。",
                "登记方式", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            return answer == DialogResult.Yes ? best.Id : null;
        }

        // ---------------- 全部注册 ----------------

        /// <summary>全部注册：8 个口逐口登记为新跳线，生成一份新台账（整套更换或首次建库）。</summary>
        void StartRegisterAll()
        {
            JumperFingerprintConfig config;
            if (!TryResolveConfig(out config)) return;

            if (_binding != null)
            {
                DialogResult answer = MessageBox.Show(this,
                    "「全部注册」会按当前 8 根跳线新建一份台账，当前内存中的台账（" +
                    _binding.Registry.Count + " 根）将被替换。\n\n磁盘上的旧台账文件不会被修改。\n\n继续？",
                    "全部注册", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
                if (answer != DialogResult.OK) return;
            }

            using (var dialog = new SaveFileDialog
            {
                Filter = "跳线台账|*.txt",
                FileName = "jumper_ledger_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                _bindingPath = dialog.FileName;
            }

            _lastCheck = null;
            BeginWork("全部注册中…");
            ClearRows();

            Task.Run(() =>
            {
                try
                {
                    JumperCaptureResult capture;
                    using (JumperMaintenanceRunner runner = JumperMaintenanceRunner.Create(Host, Com1x8, Com8x8))
                    {
                        capture = runner.CaptureBinding(config,
                            (port, text) => Report(port, text), _cts.Token);
                    }
                    JumperBindingStore.Save(_bindingPath, capture.Binding);
                    Post(() => FinishRegisterAll(capture));
                }
                catch (OperationCanceledException)
                {
                    SetStatus("已取消", Danger);
                }
                catch (Exception ex)
                {
                    SetStatus("注册失败：" + ex.Message, Danger);
                }
                finally
                {
                    Post(EndWork);
                }
            });
        }

        void FinishRegisterAll(JumperCaptureResult capture)
        {
            _binding = capture.Binding;
            RememberBindingPath();

            // 阈值由本次实测推导，回填界面并随台账一起保存
            ApplyBindingToFields(_binding.Config);
            UpdateBindingInfo();
            RefreshRows("已登记");

            JumperThresholdAdvice advice = capture.Advice;
            string text = string.Format(CultureInfo.InvariantCulture,
                "建库完成：{0} 根跳线，失败 {1} 个口；同源下限 {2:F2}、异源上限 {3:F2}，已设阈值 {4:F2}/{5:F2}",
                _binding.Registry.Count, capture.FailedPorts.Count,
                advice.GenuineFloor, advice.ImpostorCeiling,
                advice.MinSimilarity, advice.MinMargin);
            if (!advice.Separable)
            {
                text += "；口间相似度过高，当前条件下无法可靠辨口";
            }
            SetStatus(text, advice.Separable && capture.FailedPorts.Count == 0 ? Success : Warn);
        }

        // ---------------- 开发采集（原始帧） ----------------

        void BrowseRawDir()
        {
            using (var dialog = new FolderBrowserDialog { Description = "选择原始帧保存目录" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                _rawDir.Text = dialog.SelectedPath;
            }
        }

        /// <summary>默认存到仓库的 CNN/data/rawdata：从运行目录向上找到含 CNN 的仓库根。</summary>
        static string DefaultRawDir()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "CNN")))
                    return Path.Combine(dir.FullName, "CNN", "data", "rawdata");
                dir = dir.Parent;
            }
            return string.Empty;
        }

        /// <summary>
        /// 开发用：逐条路径采集原始曲线并落盘（inXX_outYY/frame_XXX.bin + manifest.csv + meta.txt）。
        /// 不读写台账、不做特征提取；固定输入采 8 条路径，勾选「输入轮询」采 8×8=64 条。
        /// 每次点击都新建 capture_yyyyMMdd_HHmmss 子目录，避免不同批次混在一起。
        /// </summary>
        void StartRawCapture()
        {
            JumperFingerprintConfig config;
            string error;
            if (!TryReadConfig(out config, out error))
            {
                SetStatus("参数错误：" + error, Danger);
                return;
            }

            string dir = (_rawDir.Text ?? string.Empty).Trim();
            if (dir.Length == 0)
            {
                BrowseRawDir();
                dir = (_rawDir.Text ?? string.Empty).Trim();
                if (dir.Length == 0) return;
            }

            int frames = (int)_frames.Value;
            bool poll = _pollInputs.Checked;
            string runDir = Path.Combine(dir, "capture_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            BeginWork(poll ? "采集原始帧（64 路）…" : "采集原始帧…");
            ClearRows();

            Task.Run(() =>
            {
                try
                {
                    JumperRawCaptureResult result;
                    using (JumperMaintenanceRunner runner = JumperMaintenanceRunner.Create(Host, Com1x8, Com8x8))
                    {
                        result = runner.CaptureRaw(config, frames, runDir, poll,
                            (p, text) => Report(p, text), _cts.Token);
                    }
                    Post(() => FinishRawCapture(result));
                }
                catch (OperationCanceledException)
                {
                    SetStatus("已取消", Danger);
                }
                catch (Exception ex)
                {
                    SetStatus("采集失败：" + ex.Message, Danger);
                }
                finally
                {
                    Post(EndWork);
                }
            });
        }

        void FinishRawCapture(JumperRawCaptureResult result)
        {
            string text = string.Format(CultureInfo.InvariantCulture,
                "原始帧已保存：{0} 帧（{1} 条路径 × {2} 帧，每帧 {3} 点）→ {4}",
                result.SavedFrames, result.RouteCount, result.FramesPerPort, result.PointCount, result.OutDir);
            if (result.FailedRoutes.Count > 0)
            {
                text += "；缺帧路径：" + string.Join(",", result.FailedRoutes.ToArray());
                SetStatus(text, Warn);
            }
            else
            {
                SetStatus(text, Success);
            }
        }

        // ---------------- 检查 ----------------

        void StartCheck()
        {
            if (_binding == null && !TryLoadRecentBinding(true))
            {
                SetStatus("请先「注册-全部」建库，或用「载入台账」选择文件", Danger);
                return;
            }
            if (_binding.Registry.Count == 0)
            {
                SetStatus("台账里还没有跳线，请先「注册-全部」建库", Danger);
                return;
            }

            // 阈值属于判定规则，不是特征参数：检查时以界面当前值为准，其余参数仍用台账快照。
            double minSim, minMargin;
            if (!TryParse(_minSim.Text, out minSim) || minSim < 0 || minSim > 1)
            {
                SetStatus("相似度下限须在 0~1 之间", Danger);
                return;
            }
            if (!TryParse(_minMargin.Text, out minMargin) || minMargin < 0 || minMargin > 2)
            {
                SetStatus("裕量下限须在 0~2 之间", Danger);
                return;
            }
            _binding.Config.MinSimilarity = minSim;
            _binding.Config.MinMargin = minMargin;

            BeginWork("检查中…");
            ClearRows();

            Task.Run(() =>
            {
                try
                {
                    using (JumperMaintenanceRunner runner = JumperMaintenanceRunner.Create(Host, Com1x8, Com8x8))
                    {
                        JumperCheckRow[] rows = runner.Check(_binding,
                            (port, text) => Report(port, text), _cts.Token);
                        Post(() => FinishCheck(rows));
                    }
                }
                catch (OperationCanceledException)
                {
                    SetStatus("已取消", Danger);
                }
                catch (Exception ex)
                {
                    SetStatus("检查失败：" + ex.Message, Danger);
                }
                finally
                {
                    Post(EndWork);
                }
            });
        }

        void FinishCheck(JumperCheckRow[] rows)
        {
            _lastCheck = rows;
            _export.Enabled = true;
            int mismatches = 0;
            int unregistered = 0;
            int uncertain = 0;
            foreach (JumperCheckRow row in rows)
            {
                Color color;
                switch (row.Verdict)
                {
                    case JumperVerdict.Match: color = Success; break;
                    case JumperVerdict.Mismatch: color = Danger; mismatches++; break;
                    case JumperVerdict.Unregistered: color = Warn; unregistered++; break;
                    case JumperVerdict.Uncertain: color = Warn; uncertain++; break;
                    default: color = TextMuted; break;
                }
                ShowRow(row.Port, row.ExpectedText, row.FarM, row.Repeatability, row.SelfSimilarity,
                    row.BestText, row.BestSimilarity, row.Margin, row.VerdictText, color);
            }

            if (mismatches > 0)
            {
                SetStatus(string.Format("检查完成：{0} 个口装错，{1} 根未注册，{2} 个口无法判定",
                    mismatches, unregistered, uncertain), Danger);
            }
            else if (unregistered > 0 || uncertain > 0)
            {
                SetStatus(string.Format("检查完成：未发现装错，{0} 根未注册跳线，{1} 个口无法判定",
                    unregistered, uncertain), Warn);
            }
            else
            {
                SetStatus("检查完成：全部与台账一致", Success);
            }
        }

        // ---------------- 台账文件 ----------------

        /// <summary>导出本次检查的逐口数值与实测向量，便于离线复核判定原因。</summary>
        void ExportCheck()
        {
            if (_binding == null || _lastCheck == null)
            {
                SetStatus("请先完成一次检查", Danger);
                return;
            }
            using (var dialog = new SaveFileDialog
            {
                Filter = "检查报告|*.txt",
                FileName = "jumper_check_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    JumperCheckReport.Write(dialog.FileName, _binding, _lastCheck);
                    SetStatus("已导出检查数据：" + dialog.FileName, Success);
                }
                catch (Exception ex)
                {
                    SetStatus("导出失败：" + ex.Message, Danger);
                }
            }
        }

        void LoadBinding()
        {
            using (var dialog = new OpenFileDialog { Filter = "跳线台账|*.txt|所有文件|*.*" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    _binding = JumperBindingStore.Load(dialog.FileName);
                    _bindingPath = dialog.FileName;
                    RememberBindingPath();
                    _lastCheck = null;
                    _export.Enabled = false;
                    UpdateBindingInfo();
                    ApplyBindingToFields(_binding.Config);
                    RefreshRows("已载入");
                    SetStatus("已载入台账：" + dialog.FileName, Success);
                }
                catch (Exception ex)
                {
                    SetStatus("载入失败：" + ex.Message, Danger);
                }
            }
        }

        void SaveBinding()
        {
            if (_binding == null || string.IsNullOrEmpty(_bindingPath)) return;
            JumperBindingStore.Save(_bindingPath, _binding);
            RememberBindingPath();
        }

        /// <summary>
        /// 最近台账路径的存放文件。放用户本地应用数据而不是程序目录：
        /// 程序目录会被清理重建，台账记忆不该跟着消失。
        /// </summary>
        static string RecentPathFile()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GM-OFDR");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "jumper-recent.txt");
        }

        static string ReadRecentPath()
        {
            try
            {
                string file = RecentPathFile();
                return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>记住本次使用/生成的台账路径；偏好写入失败不影响业务，忽略即可。</summary>
        void RememberBindingPath()
        {
            if (string.IsNullOrEmpty(_bindingPath)) return;
            try
            {
                File.WriteAllText(RecentPathFile(), _bindingPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>
        /// 载入最近一次注册生成的台账。内存里已有台账时什么都不做。
        /// 文件被删或损坏时返回 false，让调用方决定是否提示；
        /// v2 文件会按 W=0 旧口径还原（见 JumperBindingStore.Load），因此不必重新注册。
        /// </summary>
        bool TryLoadRecentBinding(bool notify)
        {
            if (_binding != null) return true;
            string path = ReadRecentPath();
            if (string.IsNullOrEmpty(path)) return false;
            if (!File.Exists(path))
            {
                if (notify) SetStatus("最近台账已不在原路径：" + path + "，请用「载入台账」重新选择一次", Danger);
                return false;
            }

            try
            {
                _binding = JumperBindingStore.Load(path);
                _bindingPath = path;
                _lastCheck = null;
                _export.Enabled = false;
                UpdateBindingInfo();
                ApplyBindingToFields(_binding.Config);
                if (notify) SetStatus("已载入最近台账：" + path, Success);
                return true;
            }
            catch (Exception ex)
            {
                if (notify) SetStatus("最近台账载入失败：" + ex.Message, Danger);
                return false;
            }
        }

        int InstalledCount()
        {
            int count = 0;
            for (int port = 1; port <= 8; port++)
            {
                if (_binding != null && _binding.InstalledAt(port) != null) count++;
            }
            return count;
        }

        int SampleCount(string id)
        {
            JumperRecord record = _binding == null ? null : _binding.FindRecord(id);
            return record == null ? 0 : record.Samples.Count;
        }

        string Describe(string id)
        {
            JumperRecord record = _binding == null ? null : _binding.FindRecord(id);
            if (record == null) return id;
            return string.IsNullOrEmpty(record.Label) ? record.Id : record.Id + " " + record.Label;
        }

        void UpdateBindingInfo()
        {
            if (_binding == null)
            {
                _bindingInfo.Text = string.Empty;
                return;
            }
            JumperFingerprintConfig c = _binding.Config;
            _bindingInfo.Text = string.Format(CultureInfo.InvariantCulture,
                "台账：库 {0} 根（已安装 {1} 根），输入通道 IN{2}，锚定 {3:F2}~{4:F2} m，段长 {5:F2} m，{6} 点",
                _binding.Registry.Count, InstalledCount(), c.InputChannel,
                c.AnchorLowM, c.AnchorHighM, c.SegmentBackM, c.Points);
            if (_binding.LegacyWithoutDetrend)
            {
                _bindingInfo.Text += "（旧版台账：未去慢变，W=0）";
            }
        }

        void ApplyBindingToFields(JumperFingerprintConfig c)
        {
            _pitch.Text = c.PitchM.ToString("0.000000", CultureInfo.InvariantCulture);
            _anchorLo.Text = c.AnchorLowM.ToString("F3", CultureInfo.InvariantCulture);
            _anchorHi.Text = c.AnchorHighM.ToString("F3", CultureInfo.InvariantCulture);
            _back.Text = c.SegmentBackM.ToString("F3", CultureInfo.InvariantCulture);
            _guard.Text = c.SegmentGuardM.ToString("F3", CultureInfo.InvariantCulture);
            _minSim.Text = c.MinSimilarity.ToString("F2", CultureInfo.InvariantCulture);
            _minMargin.Text = c.MinMargin.ToString("F2", CultureInfo.InvariantCulture);
            _input.Value = c.InputChannel;
            // 每口帧数属于开发采集参数，不随台账回填
        }

        // ---------------- 辅助 ----------------

        /// <summary>
        /// 确定本次要用的特征参数：有台账一律用台账快照（否则新旧模板不在同一坐标系），
        /// 没有台账才读开发区的参数。
        /// </summary>
        bool TryResolveConfig(out JumperFingerprintConfig config)
        {
            if (_binding != null)
            {
                config = _binding.Config;
                ApplyBindingToFields(config);
                return true;
            }

            string error;
            if (TryReadConfig(out config, out error)) return true;
            SetStatus("参数错误：" + error, Danger);
            return false;
        }

        /// <summary>读特征参数与输入通道；判定阈值不参与，由检查时单独读取。</summary>
        bool TryReadConfig(out JumperFingerprintConfig config, out string error)
        {
            config = new JumperFingerprintConfig();
            error = null;

            double pitch, lo, hi, back, guard;
            if (!TryParse(_pitch.Text, out pitch)) { error = "行→米系数不是数字"; return false; }
            if (!TryParse(_anchorLo.Text, out lo)) { error = "锚定下限不是数字"; return false; }
            if (!TryParse(_anchorHi.Text, out hi)) { error = "锚定上限不是数字"; return false; }
            if (!TryParse(_back.Text, out back)) { error = "段长不是数字"; return false; }
            if (!TryParse(_guard.Text, out guard)) { error = "保护带不是数字"; return false; }

            config.PitchM = pitch;
            config.AnchorLowM = lo;
            config.AnchorHighM = hi;
            config.SegmentBackM = back;
            config.SegmentGuardM = guard;
            config.InputChannel = (int)_input.Value;

            try
            {
                config.Validate();
            }
            catch (ArgumentOutOfRangeException ex)
            {
                error = ex.Message;
                return false;
            }
            return true;
        }

        static bool TryParse(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        void RefreshRows(string verdict)
        {
            ClearRows();
            if (_binding == null) return;
            for (int port = 1; port <= 8; port++)
            {
                string id = _binding.InstalledAt(port);
                if (id == null)
                {
                    ShowRow(port, null, double.NaN, double.NaN, double.NaN,
                        null, double.NaN, double.NaN, "未登记", TextMuted);
                    continue;
                }
                JumperRecord record = _binding.FindRecord(id);
                JumperSample latest = record != null && record.Samples.Count > 0
                    ? record.Samples[record.Samples.Count - 1] : null;
                ShowRow(port, Describe(id),
                    latest == null ? double.NaN : latest.FarM,
                    latest == null ? double.NaN : latest.Repeatability,
                    double.NaN, null, double.NaN, double.NaN, verdict, TextMuted);
            }
        }

        void ShowRow(int port, string jumper, double farM, double repeatability, double selfSim,
            string best, double bestSim, double margin, string verdict, Color color)
        {
            if (port < 1 || port > Rows) return;
            DataGridViewRow row = _grid.Rows[port - 1];
            row.Cells[1].Value = jumper ?? "—";
            row.Cells[2].Value = Fmt(farM, "F3");
            row.Cells[4].Value = Fmt(repeatability, "F3");
            row.Cells[5].Value = Fmt(selfSim, "F3");
            row.Cells[6].Value = best ?? "—";
            row.Cells[7].Value = Fmt(bestSim, "F3");
            row.Cells[8].Value = Fmt(margin, "F3");
            row.Cells[9].Value = verdict;
            row.Cells[9].Style.ForeColor = color;
        }

        static object Fmt(double value, string format)
        {
            return double.IsNaN(value) ? (object)"—" : value.ToString(format, CultureInfo.InvariantCulture);
        }

        void ClearRows()
        {
            for (int i = 0; i < Rows; i++)
            {
                for (int c = 1; c < Cols; c++)
                {
                    _grid.Rows[i].Cells[c].Value = null;
                    _grid.Rows[i].Cells[c].Style.ForeColor = TextMain;
                }
                _grid.Rows[i].Cells[3].Value = "—";
                _grid.Rows[i].Cells[9].Value = "—";
            }
        }

        void Report(int port, string text)
        {
            Post(() =>
            {
                if (port >= 1 && port <= Rows)
                {
                    _grid.Rows[port - 1].Cells[3].Value = text;
                    _grid.Rows[port - 1].Cells[3].Style.ForeColor = Accent;
                }
            });
        }

        /// <summary>后台线程安全地回到 UI 线程；控件已释放时静默跳过。</summary>
        void Post(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                // 窗口正在关闭，丢弃这次回调
            }
        }

        void BeginWork(string text)
        {
            _cts = new CancellationTokenSource();
            _register.Enabled = false;
            _check.Enabled = false;
            _load.Enabled = false;
            _export.Enabled = false;
            _browse.Enabled = false;
            _rawCapture.Enabled = false;
            _pollInputs.Enabled = false;
            UseWaitCursor = true;
            SetStatus(text, Accent);
        }

        void EndWork()
        {
            _register.Enabled = true;
            _check.Enabled = true;
            _load.Enabled = true;
            _export.Enabled = _lastCheck != null;
            _browse.Enabled = true;
            _rawCapture.Enabled = true;
            _pollInputs.Enabled = true;
            UseWaitCursor = false;
            if (_cts != null)
            {
                _cts.Dispose();
                _cts = null;
            }
        }

        void SetStatus(string text, Color color)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => SetStatus(text, color))); return; }
            _status.Text = text;
            _status.ForeColor = color;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _cts != null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }
            base.Dispose(disposing);
        }
    }
}
