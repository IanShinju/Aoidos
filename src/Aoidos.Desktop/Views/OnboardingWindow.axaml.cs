using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Aoidos.Desktop.Views;

public partial class OnboardingWindow : Window
{
    private readonly Action _onCompleted;
    private int _step;

    private static readonly IBrush ActiveBarBrush = new SolidColorBrush(Color.Parse("#D4A574"));
    private static readonly IBrush InactiveBarBrush = new SolidColorBrush(Color.Parse("#2A323F"));

    public OnboardingWindow() : this(() => { })
    {
    }

    public OnboardingWindow(Action onCompleted)
    {
        _onCompleted = onCompleted;
        InitializeComponent();

        HeaderDragRegion.PointerPressed += OnHeaderPointerPressed;
        KeyDown += OnKeyDownHandler;
        Closed += (_, _) => _onCompleted();
        RenderStep();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
            BeginMoveDrag(e);
    }

    private void OnKeyDownHandler(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        if (_step > 0)
        {
            _step--;
            RenderStep();
        }
    }

    private void OnNextClick(object? sender, RoutedEventArgs e)
    {
        if (_step < 2)
        {
            _step++;
            RenderStep();
        }
        else
        {
            Close();
        }
    }

    private void OnSkipClick(object? sender, RoutedEventArgs e) => Close();

    private void RenderStep()
    {
        Step1Panel.IsVisible = _step == 0;
        Step2Panel.IsVisible = _step == 1;
        Step3Panel.IsVisible = _step == 2;

        StepBar0.Background = _step >= 0 ? ActiveBarBrush : InactiveBarBrush;
        StepBar1.Background = _step >= 1 ? ActiveBarBrush : InactiveBarBrush;
        StepBar2.Background = _step >= 2 ? ActiveBarBrush : InactiveBarBrush;

        BackBtn.IsVisible = _step > 0;
        StepLabel.Text = $"Passo {_step + 1} de 3";
        NextBtn.Content = _step switch
        {
            0 => "Configurar contas",
            1 => "Continuar",
            _ => "Começar a ouvir"
        };
    }
}
