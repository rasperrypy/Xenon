using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Xenon.Editor;

/// <summary>Small modal dialog that asks for a key and a display name (used when cloning an entry).</summary>
public sealed class TextPromptWindow : Window
{
    private readonly TextBox _first;
    private readonly TextBox _second;
    private readonly TextBlock _error;
    private readonly Func<string, string, string?>? _validate;

    public TextPromptWindow(string title, string intro, string labelFirst, string valueFirst, string labelSecond, string valueSecond, string okText, Func<string, string, string?>? validate = null)
    {
        _validate = validate;
        Title = title;
        Width = 520;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush.Parse("#0E131A");
        _first = new TextBox { Text = valueFirst, Watermark = labelFirst };
        _second = new TextBox { Text = valueSecond, Watermark = labelSecond };
        _error = new TextBlock { Foreground = Brush.Parse("#F07A7A"), TextWrapping = TextWrapping.Wrap, MinHeight = 34, FontSize = 12 };

        var stack = new StackPanel { Margin = new Thickness(22), Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brush.Parse("#E7EEF5") });
        stack.Children.Add(new TextBlock { Text = intro, Foreground = Brush.Parse("#94A4B5"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
        stack.Children.Add(new TextBlock { Text = labelFirst, Foreground = Brush.Parse("#49D6C4"), FontSize = 12, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(_first);
        stack.Children.Add(new TextBlock { Text = labelSecond, Foreground = Brush.Parse("#49D6C4"), FontSize = 12, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(_second);
        stack.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(16, 7), Background = Brush.Parse("#24303E"), Foreground = Brush.Parse("#E7EEF5") };
        var ok = new Button { Content = okText, Padding = new Thickness(16, 7), Background = Brush.Parse("#49D6C4"), Foreground = Brush.Parse("#0E131A"), FontWeight = FontWeight.SemiBold };
        cancel.Click += (_, _) => Close(null);
        ok.Click += (_, _) => TryAccept();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        stack.Children.Add(buttons);
        Content = stack;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(null);
            else if (e.Key == Key.Enter) TryAccept();
        };
        Opened += (_, _) => _first.Focus();
    }

    private void TryAccept()
    {
        var first = (_first.Text ?? string.Empty).Trim();
        var second = (_second.Text ?? string.Empty).Trim();
        var error = _validate?.Invoke(first, second);
        if (!string.IsNullOrEmpty(error))
        {
            _error.Text = error;
            return;
        }
        Close((first, second));
    }
}
