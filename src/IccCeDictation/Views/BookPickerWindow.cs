using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using IccCeDictation.Models;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 选词库的窗口：把索引里的 group 拆成目录树，像资源管理器一样一级一级展开。
    /// 词库可以放很多层（版本 / 年级 / 单元），平铺的下拉框看不出来，所以单独开一个窗口。
    /// </summary>
    public sealed class BookPickerWindow : Window
    {
        private readonly List<BookRef> _books = new List<BookRef>();
        private readonly BookRef _current;

        private readonly TreeView _tree = new TreeView();
        private readonly TextBox _filter = new TextBox();
        private readonly TextBlock _hint = new TextBlock();
        private readonly TextBlock _title = new TextBlock();
        private readonly PillButton _btnOpen;

        private Border _highlighted;

        public BookRef Selected { get; private set; }

        /// <summary>内嵌到面板里时置 true：不再设置 DialogResult，改用 <see cref="Finished"/> 通知调用方。</summary>
        public bool Embedded { get; private set; }

        /// <summary>结束事件，参数 true = 选了词库，false = 取消。</summary>
        public event EventHandler<bool> Finished;

        /// <summary>切成内嵌模式（在 <see cref="DetachContent"/> 之前调用）。</summary>
        public void Embed()
        {
            Embedded = true;
            // 抽屉自带标题，内容里的重复标题藏起来
            _title.Visibility = Visibility.Collapsed;
        }

        /// <summary>把界面从窗口里摘下来，交给面板的 <see cref="PanelSheet"/> 托管。</summary>
        public FrameworkElement DetachContent()
        {
            var content = Content as FrameworkElement;
            Content = null;
            return content;
        }

        /// <summary>内嵌模式下让搜索框拿到焦点。</summary>
        public void FocusFilter()
        {
            _filter.Focus();
        }

        public BookPickerWindow(IEnumerable<BookRef> books, BookRef current)
        {
            if (books != null) _books.AddRange(books);
            _current = current;

            Title = "选择词库";
            Width = 520;
            Height = 600;
            MinWidth = 420;
            MinHeight = 420;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.White;
            FontFamily = UiKit.UiFont;
            SnapsToDevicePixels = true;

            var root = new DockPanel { Margin = new Thickness(18, 16, 18, 14) };

            var header = new StackPanel();
            _title.Text = "选择词库";
            _title.FontSize = 16;
            _title.FontWeight = FontWeights.SemiBold;
            _title.FontFamily = UiKit.UiFont;
            _title.Foreground = UiKit.TextBrush;
            header.Children.Add(_title);

            var intro = UiKit.Label("按目录分级显示，双击词库直接打开。", 11.5, UiKit.Muted);
            intro.Margin = new Thickness(0, 6, 0, 10);
            header.Children.Add(intro);

            _filter.Height = 28;
            _filter.FontSize = 12.5;
            _filter.FontFamily = UiKit.UiFont;
            _filter.Padding = new Thickness(7, 0, 7, 0);
            _filter.BorderBrush = UiKit.BorderBrush;
            _filter.TextChanged += (s, e) => BuildTree();

            // 搜索框的占位文字（WPF 没有内置 placeholder，用一层不吃鼠标的 TextBlock 顶着）
            var filterHost = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            var placeholder = UiKit.Label("搜索词库或目录…", 12.5, UiKit.Faint);
            placeholder.Margin = new Thickness(9, 0, 0, 0);
            placeholder.IsHitTestVisible = false;
            filterHost.Children.Add(_filter);
            filterHost.Children.Add(placeholder);
            _filter.TextChanged += (s, e) =>
                placeholder.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            header.Children.Add(filterHost);

            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var bottom = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            _btnOpen = new PillButton("打开", Accept, PillStyle.Primary, 12.5);
            _btnOpen.SetEnabled(false);
            bottom.Children.Add(new PillButton("取消", () => Finish(false), PillStyle.Default, 12.5));
            bottom.Children.Add(_btnOpen);

            _hint.FontSize = 11.5;
            _hint.FontFamily = UiKit.UiFont;
            _hint.Foreground = UiKit.Muted;
            _hint.TextWrapping = TextWrapping.Wrap;
            _hint.Margin = new Thickness(0, 8, 0, 0);
            _hint.Text = "共 " + _books.Count + " 个词库";

            var footer = new StackPanel();
            footer.Children.Add(_hint);
            footer.Children.Add(bottom);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            _tree.BorderBrush = UiKit.BorderBrush;
            _tree.BorderThickness = new Thickness(1);
            _tree.Background = Brushes.White;
            _tree.FontSize = 12.5;
            _tree.FontFamily = UiKit.UiFont;
            _tree.Padding = new Thickness(6);
            _tree.ItemContainerStyle = BuildItemStyle();
            _tree.SelectedItemChanged += (s, e) => OnSelectionChanged();
            _tree.MouseDoubleClick += (s, e) => Accept();
            _tree.KeyDown += OnTreeKeyDown;
            root.Children.Add(_tree);

            Content = root;

            BuildTree();

            Loaded += (s, e) => _filter.Focus();
        }

        #region 建树

        /// <summary>选中行给个明显的浅蓝底，默认主题在插件窗口里几乎看不出来。</summary>
        private static Style BuildItemStyle()
        {
            var style = new Style(typeof(TreeViewItem));

            var selected = new Trigger { Property = TreeViewItem.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.BackgroundProperty, UiKit.Hex("#DCE8FF")));
            selected.Setters.Add(new Setter(Control.BorderBrushProperty, UiKit.Hex("#B9D2FF")));
            selected.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
            style.Triggers.Add(selected);

            var hover = new Trigger { Property = TreeViewItem.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty, UiKit.Hex("#F1F5FD")));
            style.Triggers.Add(hover);

            return style;
        }

        private void BuildTree()
        {
            _tree.Items.Clear();

            var keyword = (_filter.Text ?? "").Trim();
            var folders = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase);
            TreeViewItem currentLeaf = null;

            foreach (var book in _books)
            {
                if (keyword.Length > 0 && !Matches(book, keyword)) continue;

                ItemsControl parent = _tree;
                var path = "";

                foreach (var segment in book.GroupSegments())
                {
                    path = path.Length == 0 ? segment : path + "/" + segment;

                    TreeViewItem folder;
                    if (!folders.TryGetValue(path, out folder))
                    {
                        folder = MakeFolder(segment);
                        folders[path] = folder;
                        parent.Items.Add(folder);
                    }
                    parent = folder;
                }

                var leaf = MakeLeaf(book);
                parent.Items.Add(leaf);

                if (ReferenceEquals(book, _current)) currentLeaf = leaf;
            }

            // 词库不多、或者正在搜索时全部展开；否则只展开当前词库所在的那条路径
            var expandAll = keyword.Length > 0 || _books.Count <= 40;
            foreach (var folder in folders.Values) folder.IsExpanded = expandAll;

            if (currentLeaf != null)
            {
                ExpandAncestors(currentLeaf);
                currentLeaf.IsSelected = true;
                currentLeaf.BringIntoView();
            }

            if (_tree.Items.Count == 0)
            {
                var empty = new TreeViewItem
                {
                    Header = UiKit.Label(keyword.Length > 0 ? "没有匹配的词库" : "这个源是空的", 12.5, UiKit.Muted),
                    IsEnabled = false
                };
                _tree.Items.Add(empty);
            }

            OnSelectionChanged();
        }

        private static bool Matches(BookRef book, string keyword)
        {
            var name = book.Name ?? "";
            var group = book.Group ?? "";
            return name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0
                || group.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static TreeViewItem MakeFolder(string name)
        {
            var label = UiKit.Label(name, 12.5, UiKit.TextBrush, FontWeights.SemiBold);
            var item = new TreeViewItem { Header = label, IsExpanded = true };
            return item;
        }

        private static TreeViewItem MakeLeaf(BookRef book)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };

            var name = UiKit.Label(book.Name, 12.5, UiKit.TextBrush);
            panel.Children.Add(name);

            var meta = UiKit.Label(book.Count > 0 ? "（" + book.Count + " 条）" : "", 11, UiKit.Faint);
            meta.Margin = new Thickness(6, 0, 0, 0);
            panel.Children.Add(meta);

            var border = new Border
            {
                Child = panel,
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 2, 8, 2)
            };

            return new TreeViewItem { Header = border, Tag = book, ToolTip = book.DisplayPath };
        }

        private static void ExpandAncestors(TreeViewItem item)
        {
            var parent = ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem;
            while (parent != null)
            {
                parent.IsExpanded = true;
                parent = ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem;
            }
        }

        #endregion

        #region 选择

        private void OnSelectionChanged()
        {
            var item = _tree.SelectedItem as TreeViewItem;
            var book = item == null ? null : item.Tag as BookRef;

            // 默认主题的选中底色在插件窗口里几乎看不见，这里自己给词库那行刷底色
            if (_highlighted != null)
            {
                _highlighted.Background = Brushes.Transparent;
                _highlighted = null;
            }

            var row = item == null ? null : item.Header as Border;
            if (row != null)
            {
                row.Background = UiKit.Hex("#DCE8FF");
                _highlighted = row;
            }

            _btnOpen.SetEnabled(book != null);
            _hint.Text = book == null
                ? "共 " + _books.Count + " 个词库"
                : book.DisplayPath + (book.Count > 0 ? " · " + book.Count + " 条" : "");
        }

        private void OnTreeKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Accept();
        }

        private void Accept()
        {
            var item = _tree.SelectedItem as TreeViewItem;
            var book = item == null ? null : item.Tag as BookRef;

            if (book == null)
            {
                // 选中的是目录：展开/收起一下，不关窗
                if (item != null && item.HasItems) item.IsExpanded = !item.IsExpanded;
                return;
            }

            Selected = book;

            Finish(true);
        }

        /// <summary>结束：内嵌模式发事件，独立窗口模式按 DialogResult 关窗。</summary>
        public void Finish(bool ok)
        {
            if (Embedded)
            {
                var handler = Finished;
                if (handler != null) handler(this, ok);
                return;
            }

            try
            {
                DialogResult = ok;
            }
            catch (InvalidOperationException)
            {
                // 不是 ShowDialog 打开的（自测里直接构造），关掉就行
                Close();
            }
        }

        #endregion
    }
}
