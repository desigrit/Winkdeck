using System.Text;

namespace HQ;

// One reader per listening session. Keep the same native scroll surface through
// source changes, dashboard layout passes and switches between themes.
internal sealed class CaptionTranscript : IDisposable
{
    const int BlockSize = 16;
    readonly CaptionBuffer _buffer;
    readonly Grid _reading = new();
    readonly Func<bool> _motion;
    int _historyCount;
    double _size;

    public Grid Panel { get; } = new();
    public CaptionScrollViewer Host { get; }
    public CaptionScrollFollower Scroll { get; }
    public Button Skip { get; }
    public TextBlock Current { get; } = Text("", 59, White, true).Type(540, -35);
    public StackPanel History { get; } = new();

    public CaptionTranscript(CaptionBuffer buffer, Func<bool> motion)
    {
        _buffer = buffer;
        _motion = motion;
        Current.TextWrapping = TextWrapping.Wrap;
        Current.TextTrimming = TextTrimming.None;
        AutomationProperties.SetLiveSetting(Current, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        History.Margin = new(0, 0, 0, 20);
        _reading.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Children = { History, Current } });
        Host = new CaptionScrollViewer(_reading) { Margin = new(0, 0, 0, 33) };
        Scroll = new CaptionScrollFollower(Host, motion);
        Skip = Btn("Skip to current", () => Scroll.Resume(animate: true), "\uE74B", 22, "F1F2F4", "202226");
        Skip.Width = 232;
        Skip.Height = 54;
        Skip.HorizontalAlignment = HorizontalAlignment.Center;
        Skip.VerticalAlignment = VerticalAlignment.Bottom;
        Skip.Show(false);
        Panel.Children.Add(Host);
        Panel.Children.Add(Skip);
        Scroll.Changed += ShowSkip;
        buffer.LinesChanged += Render;
    }

    public void Place(double width, double height, bool snug)
    {
        bool narrow = width < 760;
        Panel.Place(narrow ? 22 : 41, narrow ? 150 : 127, width - (narrow ? 44 : 82), height - (narrow ? 162 : 139));
        _reading.MinHeight = Panel.Height - Host.Margin.Bottom;
        double size = narrow ? 30 : snug ? 38 : 46;
        if (_size == 0)
        {
            _size = size;
            Render(0);
        }
        else if (_size != size)
        {
            _size = size;
            foreach (TextBlock block in History.Children) block.FontSize = size;
        }
        Current.FontSize = narrow ? 38 : snug ? 48 : 59;
        Scroll.RequestFollow();
    }

    void ShowSkip()
    {
        bool show = Scroll.CanSkipToCurrent;
        if (show == (Skip.Visibility == Visibility.Visible)) return;
        // Reserve space for the button without covering the line being read.
        Host.Margin = new(0, 0, 0, show ? 64 : 33);
        _reading.MinHeight = Panel.Height - Host.Margin.Bottom;
        Skip.Show(show);
        if (show && _motion()) Arrive(Skip, 6);
    }

    void Render(int changed)
    {
        var lines = _buffer.Lines;
        int prior = Math.Max(0, lines.Count - 1);
        // Group older lines to avoid a control per utterance or a single giant
        // TextBlock. The usual partial update only touches the live line.
        if (prior != _historyCount || changed < prior)
        {
            int blocks = (prior + BlockSize - 1) / BlockSize;
            while (History.Children.Count > blocks)
            {
                int last = History.Children.Count - 1;
                ((TextBlock)History.Children[last]).Text = "";
                History.Children.RemoveAt(last);
            }
            for (int i = Math.Min(changed, Math.Min(prior, _historyCount)) / BlockSize; i < blocks; i++)
            {
                if (i == History.Children.Count)
                {
                    var block = Text("", _size, "C2C6CE").Type(450, -35);
                    block.TextWrapping = TextWrapping.Wrap;
                    block.TextTrimming = TextTrimming.None;
                    block.CanBeScrollAnchor = true;
                    History.Children.Add(block);
                }
                int start = i * BlockSize, end = Math.Min(start + BlockSize, prior);
                var text = new StringBuilder(lines[start]);
                for (int j = start + 1; j < end; j++) text.Append('\n').Append(lines[j]);
                ((TextBlock)History.Children[i]).Text = text.ToString();
            }
            _historyCount = prior;
        }
        History.Show(prior > 0);
        Current.Text = lines.Count == 0 ? "" : lines[^1];
        Scroll.RequestFollow();
    }

    public void Dispose()
    {
        _buffer.LinesChanged -= Render;
        Scroll.Dispose();
        Current.Text = "";
        foreach (TextBlock block in History.Children) block.Text = "";
        History.Children.Clear();
        Skip.Show(false);
    }
}
