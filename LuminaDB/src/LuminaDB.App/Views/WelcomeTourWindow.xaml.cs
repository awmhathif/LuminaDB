using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LuminaDB.Core.Admin;

namespace LuminaDB.App.Views
{
    public partial class WelcomeTourWindow : Window
    {
        private sealed class Card
        {
            internal Card(string section, string title, string lead, string first, string second, string cueLabel, string cue,
                string ink, string fill, string drawing)
            {
                Section = section; Title = title; Lead = lead; First = first; Second = second; CueLabel = cueLabel;
                Cue = cue; Ink = ink; Fill = fill; Drawing = Geometry.Parse(drawing);
            }
            internal readonly string Section, Title, Lead, First, Second, CueLabel, Cue, Ink, Fill;
            internal readonly Geometry Drawing;
        }

        private static readonly Card[] Cards =
        {
            new Card("THE WORKBENCH", "A home for your local projects",
                "LuminaDB puts a local database, a PHP web server and database tools in one desktop app.",
                "Use the binder tabs down the side to move from a project to its SQL, tables or diagram.",
                "Your projects stay on this PC by default. Nearby Share and Live Demo are separate features you turn on yourself.",
                "FIRST MOVE", "On Today, choose Start everything when you’re ready to work.",
                "Blue", "BlueSoft", "M9,10 H35 V35 H9 Z M15,10 V35 M5,15 H12 M5,22 H12 M5,29 H12 M20,17 H29 M20,22 H32 M20,27 H27 M35,16 H40 V21 H35 M35,25 H40 V30 H35"),
            new Card("TODAY + PROJECTS", "Start a project, not a stack",
                "Today shows what’s running. Projects is where you create and open your local PHP work.",
                "Create a project from a template, or bring in an existing project folder.",
                "Use its local browser link to test it. If a PHP page breaks, check the project’s logs from the same tab.",
                "F1 • F2", "F1 opens Today. F2 opens Projects.",
                "Green", "GreenSoft", "M5,14 H18 L22,18 H42 L39,35 H8 Z M7,14 V9 H17 L21,12 H34 V17 M20,24 L16,28 L20,31 M28,24 L32,28 L28,31"),
            new Card("SQL NOTEBOOK", "Write, check, run",
                "Pick a database in Notebook and write a query. Suggestions and inline checks help catch mistakes before you run it.",
                "Keep reusable SQL as snippets. Results appear below the editor and can be copied or exported.",
                "Start with SELECT when you’re exploring. Check the database and WHERE clause before changing rows.",
                "F3 • CTRL + ENTER", "F3 opens Notebook. Ctrl+Enter runs the statement or selection.",
                "Blue", "BlueSoft", "M8,8 H40 V35 H8 Z M8,14 H40 M12,11 H13 M16,11 H17 M20,11 H21 M18,19 L14,23 L18,27 M27,19 L31,23 L27,27 M23,18 L20,29 M14,31 H32"),
            new Card("TABLES + ER DIAGRAMS", "See the data, then its shape",
                "Tables is for inspecting rows and structure. Diagram shows how your tables are connected.",
                "Switch between rows, columns and indexes without rewriting a query.",
                "Use Diagram to review relationships or export a view of your schema for a report.",
                "F4 • F5", "F4 opens Tables. F5 opens Diagram.",
                "Amber", "AmberSoft", "M6,7 H21 V21 H6 Z M27,24 H42 V37 H27 Z M6,12 H21 M27,29 H42 M10,16 H16 M31,33 H38 M21,16 H31 V24 M26,24 H36"),
            new Card("IMPORT + MAIL + SHARE", "Bring files in. Share only what you choose.",
                "Import can preview SQL dumps, CSV files and Excel sheets before you apply them.",
                "Mail catches messages from your local projects so you can inspect them without sending them to real inboxes.",
                "Nearby Share moves selected files on trusted Wi-Fi or Ethernet. Incoming files wait for you to choose where to save them.",
                "F6 • F11 • SAME NETWORK", "F6 opens Import. F11 opens Mail. Start Nearby Share from Today.",
                "Blue", "BlueSoft", "M5,14 H30 V32 H5 Z M6,15 L17,24 L29,15 M34,7 L39,12 L34,17 M39,12 H27 M35,26 H44 M40,22 L44,26 L40,30"),
            new Card("SAFETY NET", "Know what you can undo",
                "Doctor checks common setup problems. Backups gives you restore points, and Undo is available for supported changes.",
                "Right-click a row or binder tab for actions that apply to that item. Read the confirmation before a destructive change.",
                "Settings controls the theme and backup schedule. You can reopen this tour there under Quick tips.",
                "F9 • F10 • F12", "F9 opens Doctor, F10 opens Backups, and F12 opens Settings.",
                "Green", "GreenSoft", "M24,5 L39,11 V22 C39,30 33,36 24,39 C15,36 9,30 9,22 V11 Z M17,22 L22,27 L31,17")
        };

        private readonly WelcomeTour _tour = new WelcomeTour();

        public WelcomeTourWindow()
        {
            InitializeComponent();
            if (Environment.GetEnvironmentVariable("LUMINA_OFFSCREEN") == "1")
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -18800;
                Top = 0;
            }
            for (int i = 0; i < WelcomeTour.CardCount; i++)
                ProgressMarks.Children.Add(new Border { Margin = new Thickness(0, 0, i == WelcomeTour.CardCount - 1 ? 0 : 4, 0) });
            RenderCard(false);
            Loaded += (_, __) => { if (IsActive) NextButton.Focus(); };
        }

        private void RenderCard(bool transition)
        {
            var card = Cards[_tour.Position];
            StepNumber.Text = (_tour.Position + 1).ToString(CultureInfo.InvariantCulture) + " / " + Cards.Length.ToString(CultureInfo.InvariantCulture);
            Kicker.Text = card.Section;
            CardTitle.Text = card.Title;
            Lead.Text = card.Lead;
            ActionOne.Text = card.First;
            ActionTwo.Text = card.Second;
            CueLabel.Text = card.CueLabel;
            Cue.Text = card.Cue;
            SealInk.Data = card.Drawing;
            SealInk.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, card.Ink);
            Seal.SetResourceReference(Border.BackgroundProperty, card.Fill);
            Kicker.SetResourceReference(TextBlock.ForegroundProperty, card.Ink);

            for (int i = 0; i < Cards.Length; i++)
                ((Border)ProgressMarks.Children[i]).SetResourceReference(Border.BackgroundProperty,
                    i == _tour.Position ? "Blue" : i < _tour.Position ? "Ink3" : "Rule");
            BackButton.IsEnabled = _tour.CanGoBack;
            NextButton.Content = _tour.IsLast ? "Done" : "Next";
            PageScroll.ScrollToTop();
            if (transition)
            {
                if (SystemParameters.ClientAreaAnimation && IsVisible)
                    PageCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.62, 1, TimeSpan.FromMilliseconds(140)) { FillBehavior = FillBehavior.Stop });
                if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                    UIElementAutomationPeer.CreatePeerForElement(CardTitle)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (!_tour.CanGoBack) return;
            _tour.Back();
            RenderCard(true);
            if (!_tour.CanGoBack && BackButton.IsKeyboardFocused) NextButton.Focus();
        }

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            _tour.Advance();
            if (_tour.Finished) Close();
            else RenderCard(true);
        }

        private void Skip_Click(object sender, RoutedEventArgs e) => Close();

        private void OnTourKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }
    }
}
