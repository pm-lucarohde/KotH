using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using KotH.Client.Localization;

namespace KotH.Client.Tutorial
{
    /// <summary>The first start's question: Yes plays the introduction, No goes to the menu.
    /// Either way the tutorial counts as offered (MainMenu marks it).</summary>
    public partial class TutorialPromptView : UserControl
    {
        /// <summary>The answer: true for the introduction.</summary>
        public event Action<bool> Answered;

        public TutorialPromptView()
        {
            InitializeComponent();
            Yes.Click += (_, _) => Answered?.Invoke(true);
            No.Click += (_, _) => Answered?.Invoke(false);
            ApplyLanguage();
        }

        public void ApplyLanguage()
        {
            Title.Text = Loc.T("tutorial.prompt.title");
            Body.Text = Loc.T("tutorial.prompt.body");
            Yes.Content = Loc.T("tutorial.prompt.yes");
            No.Content = Loc.T("tutorial.prompt.no");
        }

        /// <summary>The dialog for its overlay, out of the view.</summary>
        public Control TakePart()
        {
            Parts.Children.Clear();
            return DialogPart;
        }

        /// <summary>Test aid: answers as if clicked.</summary>
        public void Pretend(bool yes) => (yes ? Yes : No).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
