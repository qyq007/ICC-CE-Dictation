using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using IccCeDictation.Models;
using IccCeDictation.Services;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 词库源管理窗口。
    /// 官方源由插件内置（OfficialSources），这里只读显示、不能编辑或删除；
    /// 用户源可以添加、编辑、停用、删除。
    /// </summary>
    public sealed class SourceManagerWindow : Window
    {
        private readonly DictationSettings _settings;
        private readonly ListBox _list = new ListBox();
        private TextBox _txtName;
        private TextBox _txtUrl;
        private readonly TextBlock _editorTitle = new TextBlock();
        private readonly TextBlock _hint = new TextBlock();
        private readonly TextBlock _title = new TextBlock();
        private readonly Grid _listPage = new Grid();
        private readonly StackPanel _editPage = new StackPanel();
        private PillButton _btnEdit;
        private PillButton _btnDelete;
        private PillButton _btnToggle;

        private WordBookSource _editing;
        private WordBookSource _pendingDelete;

        public bool Changed { get; private set; }

        /// <summary>内嵌到面板里时置 true：关窗改成发事件，交给 <see cref="PanelSheet"/> 收起。</summary>
        public bool Embedded { get; private set; }

        /// <summary>结束事件（关闭时触发，参数固定 false）。</summary>
        public event EventHandler<bool> Finished;

        public void Embed()
        {
            Embedded = true;
            // 抽屉自己已经有标题，内容里的重复标题就藏起来
            _title.Visibility = Visibility.Collapsed;

            // 抽屉的高度是有限的：编辑表单换成「第二页」，不叠加在列表下面，
            // 这样那排按钮和「保存」永远在可视区里，不会被挤出面板。
            // 列表本身照旧填满剩余空间，只是最低高度降一点，矮面板时不至于溢出。
            _list.MinHeight = 120;

            // 抽屉顶部有「返回」，底下这个「关闭」就多余了
            _bottom.Visibility = Visibility.Collapsed;

            // 面板再矮也不至于把按钮裁掉：整块内容放进滚动区
            if (Content is FrameworkElement content)
            {
                Content = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Focusable = false,
                    Content = content
                };
            }
        }

        /// <summary>把界面从窗口里摘下来，交给面板的 <see cref="PanelSheet"/> 托管。</summary>
        public FrameworkElement DetachContent()
        {
            var content = Content as FrameworkElement;
            Content = null;
            return content;
        }

        /// <summary>关闭：内嵌模式发事件，独立窗口模式关窗。</summary>
        public void Finish()
        {
            if (Embedded)
            {
                var handler = Finished;
                if (handler != null) handler(this, false);
                return;
            }

            Close();
        }

        public SourceManagerWindow(DictationSettings settings)
        {
            _settings = settings ?? new DictationSettings();
            _settings.Normalize();
            if (_settings.Sources == null) _settings.Sources = new List<WordBookSource>();

            Title = "词库源管理";
            Width = 560;
            Height = 560;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.White;
            FontFamily = UiKit.UiFont;
            SnapsToDevicePixels = true;

            // 用 Grid 而不是 StackPanel：嵌进面板抽屉后高度会被拉满，
            // 让列表吃掉多余空间，避免下面空一大块。
            // 行：标题 / 页面（列表或编辑表单）/ 提示 / 关闭
            var root = new Grid { Margin = new Thickness(18, 16, 18, 16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _title.Text = "词库源";
            _title.FontSize = 16;
            _title.FontWeight = FontWeights.SemiBold;
            _title.FontFamily = UiKit.UiFont;
            _title.Foreground = UiKit.TextBrush;
            root.Children.Add(_title);

            // ── 页面容器：列表页与编辑页同一时刻只显示一个 ──────────
            var pages = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            Grid.SetRow(pages, 1);
            root.Children.Add(pages);

            BuildListPage();
            pages.Children.Add(_listPage);

            BuildEditor();
            _editPage.Visibility = Visibility.Collapsed;
            pages.Children.Add(_editPage);

            _hint.Text = "";
            _hint.FontSize = 11.5;
            _hint.FontFamily = UiKit.UiFont;
            _hint.Foreground = UiKit.Muted;
            _hint.TextWrapping = TextWrapping.Wrap;
            _hint.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(_hint, 2);
            root.Children.Add(_hint);

            _bottom = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            _bottom.Children.Add(new PillButton("关闭", Finish, PillStyle.Primary, 12.5));
            Grid.SetRow(_bottom, 3);
            root.Children.Add(_bottom);

            Content = root;

            RebuildList();
            UpdateButtons();
        }

        private StackPanel _bottom;

        /// <summary>列表页：简介 + 源列表 + 一排操作按钮。</summary>
        private void BuildListPage()
        {
            _listPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _listPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _listPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var intro = UiKit.Label(
                "源就是一个 index.json，里面列出该源提供的所有词库。官方源不可修改；你可以添加自己学校的共享目录或网址。",
                11.5, UiKit.Muted);
            intro.TextWrapping = TextWrapping.Wrap;
            intro.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(intro, 0);
            _listPage.Children.Add(intro);

            _list.MinHeight = 160;
            _list.BorderBrush = UiKit.BorderBrush;
            _list.BorderThickness = new Thickness(1);
            _list.Background = UiKit.Card;
            _list.SelectionChanged += (s, e) => UpdateButtons();
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.MouseDoubleClick += (s, e) => BeginEdit();
            Grid.SetRow(_list, 1);
            _listPage.Children.Add(_list);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0)
            };

            var btnAdd = new PillButton("添加源…", BeginAdd, PillStyle.Default, 12.5);
            _btnEdit = new PillButton("编辑", BeginEdit, PillStyle.Default, 12.5);
            _btnToggle = new PillButton("停用", ToggleEnabled, PillStyle.Default, 12.5);
            _btnDelete = new PillButton("删除", DeleteSelected, PillStyle.Danger, 12.5);

            actions.Children.Add(btnAdd);
            actions.Children.Add(_btnEdit);
            actions.Children.Add(_btnToggle);
            actions.Children.Add(_btnDelete);
            Grid.SetRow(actions, 2);
            _listPage.Children.Add(actions);
        }

        #region 编辑区

        private void BuildEditor()
        {
            _editPage.Margin = new Thickness(0, 0, 0, 0);
            _editPage.VerticalAlignment = VerticalAlignment.Top;

            _editorTitle.FontSize = 12.5;
            _editorTitle.FontWeight = FontWeights.SemiBold;
            _editorTitle.FontFamily = UiKit.UiFont;
            _editorTitle.Foreground = UiKit.TextBrush;
            _editorTitle.Margin = new Thickness(0, 0, 0, 10);
            _editPage.Children.Add(_editorTitle);

            _editPage.Children.Add(FieldLabel("名称"));
            _txtName = UiKit.Input();
            _txtName.Margin = new Thickness(0, 0, 0, 10);
            _editPage.Children.Add(_txtName);

            _editPage.Children.Add(FieldLabel("地址（index.json 网址，或共享目录 / 本地目录）"));
            _txtUrl = UiKit.Input();
            _txtUrl.Margin = new Thickness(0, 0, 0, 12);
            _editPage.Children.Add(_txtUrl);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(new PillButton("保存", CommitEdit, PillStyle.Primary, 12.5));
            buttons.Children.Add(new PillButton("取消", CancelEdit, PillStyle.Default, 12.5));
            _editPage.Children.Add(buttons);
        }

        private static TextBlock FieldLabel(string text)
        {
            var label = UiKit.Label(text, 11.5, UiKit.Muted);
            label.Margin = new Thickness(0, 0, 0, 4);
            return label;
        }

        private void BeginAdd()
        {
            _editing = null;
            _editorTitle.Text = "添加词库源";
            _txtName.Text = "";
            _txtUrl.Text = "";
            SetHint("示例：https://你的域名/dict/index.json  或  D:\\共享词库", false);
            ShowEditPage(true);
            FocusSoon(_txtUrl);
        }

        private void BeginEdit()
        {
            var source = SelectedSource();
            if (source == null) return;

            if (source.IsOfficial)
            {
                SetHint("官方源由插件内置，不能修改。需要调整请联系插件作者。", true);
                return;
            }

            _editing = source;
            _editorTitle.Text = "编辑词库源";
            _txtName.Text = source.Name;
            _txtUrl.Text = source.Url;
            _hint.Text = "";
            ShowEditPage(true);
            FocusSoon(_txtName);
        }

        private void CancelEdit()
        {
            ShowEditPage(false);
            _editing = null;
        }

        /// <summary>列表页与编辑表单是同一块地方的两种状态，不叠加高度。</summary>
        private void ShowEditPage(bool editing)
        {
            _editPage.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            _listPage.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
            if (!editing) _list.Visibility = Visibility.Visible;
        }

        /// <summary>刚切成可见的控件当帧还拿不到焦点，等布局走完再给。</summary>
        private static void FocusSoon(UIElement element)
        {
            if (element == null) return;

            element.Dispatcher.BeginInvoke(new Action(() =>
            {
                try { element.Focus(); }
                catch (Exception) { /* 控件已经被收起时忽略 */ }
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void CommitEdit()
        {
            var name = (_txtName.Text ?? "").Trim();
            var url = (_txtUrl.Text ?? "").Trim();

            if (url.Length == 0)
            {
                SetHint("请填写源地址。", true);
                return;
            }

            bool remote = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

            if (!remote && !Path.IsPathRooted(url))
            {
                SetHint("地址要填 http(s) 链接，或完整路径（如 D:\\共享词库）。", true);
                return;
            }

            if (name.Length == 0) name = DeriveName(url);

            if (_editing == null)
            {
                var created = new WordBookSource
                {
                    Id = WordBookStore.NewSourceId(),
                    Name = name,
                    Url = url,
                    Enabled = true
                };
                _settings.Sources.Add(created);
            }
            else
            {
                _editing.Name = name;
                _editing.Url = url;
            }

            WordBookStore.SaveSettings(_settings);
            Changed = true;
            ShowEditPage(false);
            _editing = null;
            RebuildList();
            SetHint("已保存。回到听写面板点「刷新」即可载入新源。", false);
        }

        private static string DeriveName(string url)
        {
            try
            {
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    return new Uri(url).Host;
                var trimmed = url.TrimEnd('\\', '/');
                var name = Path.GetFileName(trimmed);
                return string.IsNullOrWhiteSpace(name) ? "本地源" : name;
            }
            catch (Exception)
            {
                return "词库源";
            }
        }

        #endregion

        #region 列表

        private void RebuildList()
        {
            var previous = SelectedSource();
            var previousId = previous == null ? null : previous.Id;

            _list.Items.Clear();

            ListBoxItem toSelect = null;

            foreach (var source in OfficialSources.All)
            {
                var item = CreateRow(source);
                _list.Items.Add(item);
                if (previousId != null && string.Equals(previousId, source.Id, StringComparison.OrdinalIgnoreCase))
                    toSelect = item;
            }

            foreach (var source in _settings.Sources)
            {
                var item = CreateRow(source);
                _list.Items.Add(item);
                if (previousId != null && string.Equals(previousId, source.Id, StringComparison.OrdinalIgnoreCase))
                    toSelect = item;
            }

            if (toSelect != null) _list.SelectedItem = toSelect;
            else if (_list.Items.Count > 0) _list.SelectedIndex = 0;

            UpdateButtons();
        }

        private ListBoxItem CreateRow(WordBookSource source)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var texts = new StackPanel();

            var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
            nameRow.Children.Add(UiKit.Label(source.Name, 13, UiKit.TextBrush, FontWeights.Medium));

            var badge = new Border
            {
                Background = source.IsOfficial ? UiKit.Hex("#EAF1FF") : UiKit.Chip,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Child = UiKit.Label(
                source.IsOfficial ? "官方 · 只读" : (source.IsRemote ? "远程" : "本地"),
                10.5,
                source.IsOfficial ? UiKit.Accent : UiKit.Muted);
            nameRow.Children.Add(badge);

            if (!source.Enabled && !source.IsOfficial)
            {
                var off = UiKit.Label("已停用", 10.5, UiKit.Faint);
                off.Margin = new Thickness(8, 0, 0, 0);
                nameRow.Children.Add(off);
            }

            texts.Children.Add(nameRow);

            var url = UiKit.Label(
                OfficialSources.IsPlaceholder(source.Url) && source.IsOfficial
                    ? "（未配置：请在 OfficialSources.cs 里填入官方源地址）"
                    : source.Url,
                11, UiKit.Muted);
            url.TextTrimming = TextTrimming.CharacterEllipsis;
            url.MaxWidth = 420;
            url.Margin = new Thickness(0, 3, 0, 0);
            texts.Children.Add(url);

            grid.Children.Add(texts);

            var item = new ListBoxItem
            {
                Content = grid,
                Tag = source,
                Padding = new Thickness(8, 2, 8, 2),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            return item;
        }

        private WordBookSource SelectedSource()
        {
            var item = _list.SelectedItem as ListBoxItem;
            return item == null ? null : item.Tag as WordBookSource;
        }

        private void UpdateButtons()
        {
            var source = SelectedSource();
            bool editable = source != null && !source.IsOfficial;

            // 换选别的源就取消「确认删除」的状态
            if (!ReferenceEquals(_pendingDelete, source)) _pendingDelete = null;

            _btnEdit.SetEnabled(editable);
            _btnDelete.SetEnabled(editable);
            _btnToggle.SetEnabled(editable);
            _btnDelete.Text = ReferenceEquals(_pendingDelete, source) && editable ? "确认删除" : "删除";

            if (source != null && editable)
                _btnToggle.Text = source.Enabled ? "停用" : "启用";
        }

        private void ToggleEnabled()
        {
            var source = SelectedSource();
            if (source == null || source.IsOfficial) return;

            source.Enabled = !source.Enabled;
            WordBookStore.SaveSettings(_settings);
            Changed = true;
            RebuildList();
            SetHint(source.Enabled ? "已启用：" + source.Name : "已停用：" + source.Name, false);
        }

        private void DeleteSelected()
        {
            var source = SelectedSource();
            if (source == null) return;

            if (source.IsOfficial)
            {
                SetHint("官方源不能删除。", true);
                return;
            }

            // 内嵌在面板里时不弹 MessageBox（那是又一个顶层窗口，同样会被主界面压住），
            // 改成「再点一次确认」
            if (!ReferenceEquals(_pendingDelete, source))
            {
                _pendingDelete = source;
                _btnDelete.Text = "确认删除";
                SetHint("再点一次「确认删除」就删除「" + source.Name + "」；选中别的源会取消。", true);
                return;
            }

            _pendingDelete = null;
            _settings.Sources.Remove(source);
            WordBookStore.SaveSettings(_settings);
            Changed = true;
            RebuildList();
            SetHint("已删除：" + source.Name, false);
        }

        private void SetHint(string text, bool isError)
        {
            _hint.Text = text ?? "";
            _hint.Foreground = isError ? UiKit.Danger : UiKit.Muted;
        }

        #endregion
    }
}
