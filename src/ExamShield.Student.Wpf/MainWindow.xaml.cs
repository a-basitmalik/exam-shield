using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExamShield.Student.Wpf.ViewModels;

namespace ExamShield.Student.Wpf;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseRightButtonUp += OnPreviewMouseRightButtonUp;
        CommandManager.AddPreviewExecutedHandler(this, OnPreviewExecuted);
        DataObject.AddPastingHandler(this, OnPaste);
        AddHandler(DragDrop.DropEvent, new DragEventHandler(OnDrop), true);
        Closing += OnClosing;
    }

    private void PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && sender is PasswordBox box) viewModel.Pin = box.Password;
    }

    private bool InRestrictedAppContext => DataContext is MainViewModel { IsExamContext: true };

    private void OnPreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (!InRestrictedAppContext) return;
        if (e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut
            || e.Command == ApplicationCommands.Paste || e.Command == ApplicationCommands.Print)
        {
            e.Handled = true;
            Warn("Copy, cut, paste and printing are disabled inside the exam application.");
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!InRestrictedAppContext) return;
        var control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if ((control && e.Key is Key.C or Key.X or Key.V or Key.Insert) || (shift && e.Key == Key.Insert))
        {
            e.Handled = true;
            Warn("Clipboard shortcuts are disabled inside the exam application.");
        }
    }

    private void OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!InRestrictedAppContext) return;
        e.Handled = true;
        Warn("Context editing menus are disabled inside the exam application.");
    }

    private void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (!InRestrictedAppContext) return;
        e.CancelCommand();
        Warn("Paste is disabled inside the exam application.");
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!InRestrictedAppContext) return;
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        Warn("Drag and drop is disabled inside the exam application.");
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!InRestrictedAppContext) return;
        e.Cancel = true;
        Warn("The standard Close action is disabled while the local attempt is active.");
    }

    private void Warn(string reason)
    {
        if (DataContext is MainViewModel viewModel) viewModel.RecordRestrictedAction(reason);
    }
}
