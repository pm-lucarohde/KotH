using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using KotH.Client.Localization;

namespace KotH.Client.Tutorial
{
    /// <summary>The search page of the cutscene's first act, driven by TutorialCutscene: the query
    /// as typed so far, the caret, the search key pressed, then the results.</summary>
    public partial class DoogleView : UserControl
    {
        public DoogleView()
        {
            InitializeComponent();
            ApplyLanguage();
        }

        public void ApplyLanguage()
        {
            SearchText.Text = Loc.T("tutorial.doogle.search");
            LuckyText.Text = Loc.T("tutorial.doogle.lucky");
            ResultQuery.Text = Loc.T("tutorial.doogle.query");
            Count.Text = Loc.T("tutorial.doogle.count");
            VideoTitle.Text = Loc.T("tutorial.doogle.video.title");
            VideoSource.Text = Loc.T("tutorial.doogle.video.source");
            VideoSnippet.Text = Loc.T("tutorial.doogle.video.snippet");
            TextBlock[][] hits =
            {
                new[] { Site1, Url1, Title1, Snippet1 }, new[] { Site2, Url2, Title2, Snippet2 }, new[] { Site3, Url3, Title3, Snippet3 },
            };
            for (int i = 0; i < hits.Length; i++)
            {
                string key = "tutorial.doogle.hit" + (i + 1);
                hits[i][0].Text = Loc.T(key + ".site");
                hits[i][1].Text = Loc.T(key + ".url");
                hits[i][2].Text = Loc.T(key + ".title");
                hits[i][3].Text = Loc.T(key + ".snippet");
            }
        }

        /// <summary>The page and the drawn pointer, out of the view for their overlays.</summary>
        public (Control Page, Control Pointer) TakeParts()
        {
            Parts.Children.Clear();
            return (PagePart, PointerPart);
        }

        /// <summary>Back to the empty start page.</summary>
        public void Reset()
        {
            Start.IsVisible = true;
            Results.IsVisible = false;
            StartQuery.Text = "";
            Press(false, false);
            HoverVideo(false);
        }

        /// <summary>The query typed so far, with the caret on or off.</summary>
        public void Typed(string text, bool caret)
        {
            if (StartQuery.Text != text)
                StartQuery.Text = text;
            StartCaret.Opacity = caret ? 1 : 0;
        }

        /// <summary>The search key under the pointer, pressed or not.</summary>
        public void Press(bool hot, bool down)
        {
            SearchKey.Classes.Set("Hot", hot);
            SearchKey.Classes.Set("Down", down);
        }

        public void ShowResults()
        {
            Start.IsVisible = false;
            Results.IsVisible = true;
        }

        /// <summary>The video's title underlined, as a link under the pointer.</summary>
        public void HoverVideo(bool hot) => VideoTitle.TextDecorations = hot ? TextDecorations.Underline : null;

        /// <summary>Where the pointer clicks, in the page's units: the search key's and the video title's middle.</summary>
        public Point SearchAt => Middle(SearchKey);

        public Point VideoAt => Middle(VideoTitle, 0.3);

        Point Middle(Control c, double across = 0.5)
            => c.TranslatePoint(new Point(c.Bounds.Width * across, c.Bounds.Height * 0.5), PagePart) ?? new Point(960, 540);
    }
}
