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
        private readonly StackPanel _editor = new StackPanel();
        private readonly TextBox _txtName = new TextBox();
        private readonly TextBox _txtUrl = new TextBox();
        private readonly TextBlock _editorTitle = new TextBlock();
        private readonly TextBlock _hint = new TextBlock();
        private readonly PillButton _btnEdit;
        private readonly PillButton _btnDelete;
        private readonly PillButton _btnToggle;

        private WordBookSource _editing;

        public bool Changed { get; private set; }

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

            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };

            root.Children.Add(UiKit.Label("词库源", 16, UiKit.TextBrush, FontWeights.SemiBold));

            var intro = UiKit.Label(
                "源就是一个 index.json，里面列出该源提供的所有词库。官方源不可修改；你可以添加自己学校的共享目录或网址。",
                11.5, UiKit.Muted);
            intro.TextWrapping = TextWrapping.Wrap;
            intro.Margin = new Thickness(0, 6, 0, 12);
            root.Children.Add(intro);

            _list.Height = 226;
            _list.BorderBrush = UiKit.BorderBrush;
            _list.BorderThickness = new Thickness(1);
            _list.Background = UiKit.Card;
            _list.SelectionChanged += (s, e) => UpdateButtons();
            _list.MouseDoubleClick += (s, e) => BeginEdit();
            root.Children.Add(_list);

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
            root.Children.Add(actions);

            BuildEditor();
            root.Children.Add(_editor);

            _hint.Text = "";
            _hint.FontSize = 11.5;
            _hint.FontFamily = UiKit.UiFont;
            _hint.Foreground = UiKit.Muted;
            _hint.TextWrapping = TextWrapping.Wrap;
            _hint.Margin = new Thickness(0, 8, 0, 0);
            root.Children.Add(_hint);

            var bottom = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            bottom.Children.Add(new PillButton("关闭", Close, PillStyle.Primary, 12.5));
            root.Children.Add(bottom);

            Content = root;

            RebuildList();
            UpdateButtons();
        }

        #region 编辑区

        private void BuildEditor()
        {
            _editor.Visibility = Visibility.Collapsed;
            _editor.Margin = new Thickness(0, 12, 0, 0);

            _editorTitle.FontSize = 12.5;
            _editorTitle.FontWeight = FontWeights.SemiBold;
            _editorTitle.FontFamily = UiKit.UiFont;
            _editorTitle.Foreground = UiKit.TextBrush;
            _editorTitle.Margin = new Thickness(0, 0, 0, 8);
            _editor.Children.Add(_editorTitle);

            _editor.Children.Add(FieldLabel("名称"));
            _txtName.Height = 28;
            _txtName.FontSize = 12.5;
            _txtName.FontFamily = UiKit.UiFont;
            _txtName.Padding = new Thickness(6, 0, 6, 0);
            _txtName.Margin = new Thickness(0, 0, 0, 8);
            _editor.Children.Add(_txtName);

            _editor.Children.Add(FieldLabel("地址（index.json 网址，或共享目录 / 本地目录）"));
            _txtUrl.Height = 28;
            _txtUrl.FontSize = 12.5;
            _txtUrl.FontFamily = UiKit.UiFont;
            _txtUrl.Padding = new Thickness(6, 0, 6, 0);
            _txtUrl.Margin = new Thickness(0, 0, 0, 8);
            _editor.Children.Add(_txtUrl);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(new PillButton("保存", CommitEdit, PillStyle.Primary, 12.5));
            buttons.Children.Add(new PillButton("取消", CancelEdit, PillStyle.Default, 12.5));
            _editor.Children.Add(buttons);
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
            _hint.Text = "示例：https://你的域名/dict/index.json  或  D:\\共享词库";
            _hint.Foreground = UiKit.Muted;
            _editor.Visibility = Visibility.Visible;
            _txtUrl.Focus();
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
            _editor.Visibility = Visibility.Visible;
            _txtName.Focus();
        }

        private void CancelEdit()
        {
            _editor.Visibility = Visibility.Collapsed;
            _editing = null;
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
            _editor.Visibility = Visibility.Collapsed;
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

            _btnEdit.SetEnabled(editable);
            _btnDelete.SetEnabled(editable);
            _btnToggle.SetEnabled(editable);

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

            var confirm = MessageBox.Show(this,
                "确定删除词库源「" + source.Name + "」吗？\n（已缓存的词库文件会留在配置目录里）",
                "删除词库源", MessageBoxButton.OKCancel, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.OK) return;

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
