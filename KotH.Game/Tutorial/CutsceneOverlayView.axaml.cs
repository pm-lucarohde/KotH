using System;
using Avalonia.Controls;
using KotH.Client.Gamepad;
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
            ApplyLanguage(false);
        }

        /// <summary>The texts in the current language, the hints for the pad (A goes on, B skips) or the keys.</summary>
        public void ApplyLanguage(bool pad)
        {
            Skip.Content = Loc.F("tutorial.skip", pad ? Loc.PadName(PadButton.B, Pad.Style) : Loc.T("common.esc"));
            Hint.Text = pad ? Loc.PadName(PadButton.A, Pad.Style) + " ▸" : Loc.T("tutorial.next");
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
