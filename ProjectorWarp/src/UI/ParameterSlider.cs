using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Curvo.UI;

/// <summary>
/// 이름 · 슬라이더 · 숫자 입력칸을 묶은 값 하나의 조작부.
/// 대략은 끌어서, 정확히는 숫자로 맞추고, 이름을 두 번 누르면 기본값으로 돌아간다.
/// </summary>
public sealed class ParameterSlider : Grid
{
    private readonly TextBlock _label = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        // 배경이 없으면 글자 사이 빈틈에서는 두 번 누르기가 먹지 않는다.
        Background = System.Windows.Media.Brushes.Transparent,
        ToolTip = "Double-click to reset",
    };

    private readonly Slider _slider = new() { IsMoveToPointEnabled = true, Margin = new Thickness(6, 0, 8, 0) };

    private readonly TextBox _input = new()
    {
        TextAlignment = TextAlignment.Right,
        VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new Thickness(4, 2, 4, 2),
        // 입력칸이 Ctrl+Z 를 가로채면 글자만 되돌아가고 화면은 그대로다. 실행 취소는 앱이 맡는다.
        IsUndoEnabled = false,
    };

    private double _value;
    private bool _updating;

    public ParameterSlider()
    {
        Margin = new Thickness(0, 2, 0, 2);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        SetColumn(_slider, 1);
        SetColumn(_input, 2);
        Children.Add(_label);
        Children.Add(_slider);
        Children.Add(_input);

        _label.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) SetByUser(DefaultValue);
        };
        _slider.ValueChanged += (_, e) =>
        {
            if (!_updating) SetByUser(e.NewValue);
        };
        _input.GotKeyboardFocus += (_, _) => _input.SelectAll();
        _input.LostKeyboardFocus += (_, _) => CommitInput();
        _input.PreviewKeyDown += OnInputKeyDown;
        Loaded += (_, _) => ShowValue();
    }

    /// <summary>사용자가 값을 바꿨을 때만 온다. 코드에서 <see cref="Value"/> 를 바꾸면 오지 않는다.</summary>
    public event EventHandler? ValueChanged;

    public string Label
    {
        get => _label.Text;
        set
        {
            _label.Text = value;
            AutomationProperties.SetName(_slider, value);
            AutomationProperties.SetName(_input, value);
        }
    }

    public double Minimum
    {
        get => _slider.Minimum;
        set => Quietly(() => _slider.Minimum = value);
    }

    public double Maximum
    {
        get => _slider.Maximum;
        set => Quietly(() => _slider.Maximum = value);
    }

    public double DefaultValue { get; set; }

    /// <summary>화면에 보여 줄 때 곱하는 값(0.35 → 35%).</summary>
    public double DisplayScale { get; set; } = 1.0;

    public string Suffix { get; set; } = string.Empty;

    /// <summary>화면에 보이는 소수 자릿수. 값도 이 자리에서 반올림한다.</summary>
    public int Decimals { get; set; }

    /// <summary>방향키 한 번에 바뀌는 양(화면에 보이는 단위). 0 이면 마지막 자리 하나.</summary>
    public double Step { get; set; }

    /// <summary>값이 0 일 때 숫자 대신 보여 줄 글자(예: Off).</summary>
    public string? ZeroText { get; set; }

    public double Value
    {
        get => _value;
        set
        {
            _value = Round(value);
            ShowValue(); // 값이 같아도 다시 쓴다. 입력하다 만 글자가 남아 있을 수 있다.
        }
    }

    private double DisplayStep => Step > 0 ? Step : Math.Pow(10, -Decimals);

    private double Round(double value)
    {
        double shown = Step > 0
            ? Math.Round(value * DisplayScale / Step) * Step
            : Math.Round(value * DisplayScale, Decimals, MidpointRounding.AwayFromZero);
        return Math.Clamp(shown / DisplayScale, Minimum, Maximum);
    }

    private void Quietly(Action change)
    {
        bool previous = _updating;
        _updating = true;
        try
        {
            change();
        }
        finally
        {
            _updating = previous;
        }
    }

    private void SetByUser(double value)
    {
        double previous = _value;
        _value = Round(value);
        ShowValue();
        if (_value != previous) ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowValue() => Quietly(() =>
    {
        _slider.SmallChange = DisplayStep / DisplayScale;
        _slider.LargeChange = Math.Max(_slider.SmallChange, (Maximum - Minimum) / 10);
        _slider.Value = _value;
        _input.Text = _value == 0 && ZeroText is not null
            ? ZeroText
            : (_value * DisplayScale).ToString("F" + Decimals, CultureInfo.CurrentCulture) + Suffix;
    });

    private void CommitInput()
    {
        string text = _input.Text.Trim();
        if (Suffix.Length > 0 && text.EndsWith(Suffix.Trim(), StringComparison.OrdinalIgnoreCase))
            text = text[..^Suffix.Trim().Length].TrimEnd();

        // 소수점을 . 으로 쓰든 , 로 쓰든 받아들인다.
        bool parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double shown) ||
                      double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out shown);
        if (parsed && double.IsFinite(shown)) SetByUser(shown / DisplayScale);
        else ShowValue();
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                CommitInput();
                break;
            case Key.Escape:
                ShowValue();
                break;
            case Key.Up:
            case Key.Down:
                CommitInput();
                SetByUser(_value + (e.Key == Key.Up ? 1 : -1) * DisplayStep / DisplayScale);
                break;
            default:
                return;
        }
        _input.SelectAll();
        e.Handled = true;
    }
}
