using System;
using Avalonia.Controls;
using KotH.Client.Localization;

namespace KotH.Client.Tutorial
{
    /// <summary>The cutscene's arrow, speech bubble and skip button; TutorialCutscene shows, moves and fills them.</summary>
    public partial class CutsceneOverlayView : UserControl
    {
        /// <summary>The skip button was clicked.</summary>
        public event Action Skipped;

        public CutsceneOverlayView()
        {
            InitializeComponent();
            Skip.Click += (_, _) => Skipped?.Invoke();
            ApplyLanguage();
        }

        public void ApplyLanguage()
        {
            Skip.Content = Loc.T("tutorial.skip");
            Hint.Text = Loc.T("tutorial.next");
            Words.FlowDirection = Loc.IsRtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        }

        public (Control Arrow, Control Bubble, Control Skip) TakeParts()
        {
            Parts.Children.Clear();
            return (ArrowPart, BubblePart, SkipPart);
        }

        /// <summary>The bubble's text; with the tail when someone in sight says it.</summary>
        public void Say(string text, bool tail)
        {
            Line.Text = text;
            TailFill.IsVisible = TailEdge.IsVisible = tail;
        }
    }
}
