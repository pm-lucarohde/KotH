using Avalonia.Controls;
using Avalonia.Media;

namespace KotH.Client.Tutorial
{
    /// <summary>The course's banner, clock and result card; TutorialCourseView fills them, only on a change.</summary>
    public partial class TutorialHudView : UserControl
    {
        static readonly IBrush Plain = Brushes.White, Hurry = new SolidColorBrush(Color.FromRgb(0xF2, 0xC2, 0x5C)),
                               Late = new SolidColorBrush(Color.FromRgb(0xF0, 0x5A, 0x4A));

        public TutorialHudView() => InitializeComponent();

        public (Control Banner, Control Timer, Control Result) TakeParts()
        {
            Parts.Children.Clear();
            return (BannerPart, TimerPart, ResultPart);
        }

        public void Banner(string step, string title, string text)
        {
            Set(Step, step);
            Set(Title, title);
            Set(Text, text);
        }

        /// <summary>The banner's glass as laid out, in design units (the clock goes under it).</summary>
        public float BannerHeight => (float)BannerGlass.Bounds.Height;

        public void Goal(string goal)
        {
            Set(GoalLine, goal);
            GoalLine.IsVisible = goal.Length > 0;
        }

        /// <summary>The clock: white, gold under 10 s, red under 5 s.</summary>
        public void Clock(string time, string best, int secondsLeft)
        {
            Set(ClockLine, time);
            Set(BestLine, best);
            IBrush brush = secondsLeft <= 5 ? Late : secondsLeft <= 10 ? Hurry : Plain;
            if (ClockLine.Foreground != brush)
                ClockLine.Foreground = brush;
        }

        public void Result(string title, string time, string best, string again, string leave)
        {
            Set(ResultTitle, title);
            Set(ResultTime, time);
            Set(ResultBest, best);
            Set(ResultAgain, again);
            Set(ResultLeave, leave);
        }

        static void Set(TextBlock block, string text)
        {
            if (block.Text != text)
                block.Text = text;
        }
    }
}
