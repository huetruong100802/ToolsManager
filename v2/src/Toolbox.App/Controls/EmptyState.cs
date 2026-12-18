using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.Primitives;

namespace Toolbox.App.Controls;

/// <summary>
/// Trạng thái trống (plan §5.7, §5.7a): tiêu đề một dòng, giải thích ngắn, một nút. Không bao giờ để một câu trơ trọi.
/// </summary>
public sealed class EmptyState : TemplatedControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Title));
    public static readonly StyledProperty<string?> BodyProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Body));
    public static readonly StyledProperty<string?> ActionTextProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(ActionText));
    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<EmptyState, ICommand?>(nameof(Command));
    public static readonly StyledProperty<object?> CommandParameterProperty = AvaloniaProperty.Register<EmptyState, object?>(nameof(CommandParameter));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public string? ActionText { get => GetValue(ActionTextProperty); set => SetValue(ActionTextProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }
}
