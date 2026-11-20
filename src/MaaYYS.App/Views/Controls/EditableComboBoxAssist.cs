using System;
using System.Windows;
using System.Windows.Controls;

namespace MaaYYS.App.Views.Controls;

/// <summary>
/// 可编辑 <see cref="ComboBox"/> 的辅助行为：边输入边展开候选。
/// <para>
/// 为什么不用 MVVM 双向绑定 <c>IsDropDownOpen</c>：ComboBox 的下拉开关与它内部的鼠标捕获、
/// 「点外面就收起」逻辑耦合得很紧，VM 再插一手会让点击候选被先判成外部点击 ——
/// 表现就是「点候选项没反应，下拉直接收起」。这里只在「用户刚输入、且还没有完全匹配」
/// 时把下拉打开一次，其余开关全交给 ComboBox 自己。
/// </para>
/// </summary>
public static class EditableComboBoxAssist
{
    /// <summary>设为 true 时，输入内容变化且无完全匹配项就展开下拉。</summary>
    public static readonly DependencyProperty OpenDropDownOnTypeProperty =
        DependencyProperty.RegisterAttached(
            "OpenDropDownOnType",
            typeof(bool),
            typeof(EditableComboBoxAssist),
            new PropertyMetadata(false, OnOpenDropDownOnTypeChanged));

    /// <summary>记录已经挂了事件的输入框，避免模板重载后重复订阅。</summary>
    private static readonly DependencyProperty HookedEditorProperty =
        DependencyProperty.RegisterAttached(
            "HookedEditor",
            typeof(TextBox),
            typeof(EditableComboBoxAssist),
            new PropertyMetadata(null));

    public static void SetOpenDropDownOnType(DependencyObject element, bool value)
        => element.SetValue(OpenDropDownOnTypeProperty, value);

    public static bool GetOpenDropDownOnType(DependencyObject element)
        => (bool)element.GetValue(OpenDropDownOnTypeProperty);

    private static void OnOpenDropDownOnTypeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox combo)
        {
            return;
        }

        if (e.NewValue is true)
        {
            combo.Loaded += OnComboLoaded;
            if (combo.IsLoaded)
            {
                Hook(combo);
            }
        }
        else
        {
            combo.Loaded -= OnComboLoaded;
            Unhook(combo);
        }
    }

    private static void OnComboLoaded(object sender, RoutedEventArgs e) => Hook((ComboBox)sender);

    private static void Hook(ComboBox combo)
    {
        combo.ApplyTemplate();
        if (combo.Template?.FindName("PART_EditableTextBox", combo) is not TextBox editor)
        {
            return;
        }

        if (ReferenceEquals(combo.GetValue(HookedEditorProperty), editor))
        {
            return;
        }

        Unhook(combo);
        combo.SetValue(HookedEditorProperty, editor);
        editor.TextChanged += OnEditorTextChanged;
    }

    private static void Unhook(ComboBox combo)
    {
        if (combo.GetValue(HookedEditorProperty) is TextBox old)
        {
            old.TextChanged -= OnEditorTextChanged;
        }

        combo.ClearValue(HookedEditorProperty);
    }

    private static void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox editor || editor.TemplatedParent is not ComboBox combo)
        {
            return;
        }

        // 已经展开就不插手（用户正在列表里点，重新赋值会打断选中）
        if (combo.IsDropDownOpen)
        {
            return;
        }

        string text = editor.Text?.Trim() ?? string.Empty;
        if (text.Length == 0 || combo.Items.Count == 0)
        {
            return;
        }

        // 文本已经是某个候选的完整值（刚选中、或本来就填好了）就别再弹出来
        foreach (object item in combo.Items)
        {
            if (item is string candidate && string.Equals(candidate, text, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        combo.IsDropDownOpen = true;
    }
}
