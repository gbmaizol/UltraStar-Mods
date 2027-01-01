using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TvView
{
    // Brings the page to a TV and takes it away again, in the background and one order at a time.
    // After being switched on, a TV is in the network and on the list of TVs long before it accepts anything. An LG took from one to more than three
    // minutes. So the order is given again and again until the page has really come, and nothing else counts as shown.
    internal sealed class Casting
    {
        private const double patience = 600000;
        private const double longWait = 120000;
        private const double timeForTries = 60000; // for a TV that hears the order, but the page does not come
        private const int timeForPage = 20000; // an LG needs about 4 s from the order until the page connects

        private sealed class Order
        {
            public Cast.Tv Tv; // null: the page is to go from every TV
            public readonly CancellationTokenSource Stop = new();
            public readonly double Begun = Clock.NowMs;
            public volatile bool Waits; // the TV has not accepted anything so far
            public volatile bool IsOver;
            public volatile string Text;

            public string Time
            {
                get
                {
                    int seconds = (int)((Clock.NowMs - Begun) / 1000);
                    return $"{seconds / 60}:{seconds % 60:00}";
                }
            }
        }

        // The TVs by their addresses, as the search has found them.
        public readonly ConcurrentDictionary<string, Cast.Tv> Known = new();

        private readonly Bridge bridge;
        private Order order;
        private Task work = Task.CompletedTask;

        public Casting(Bridge bridge)
        {
            this.bridge = bridge;
        }

        // The TV to which the page is being brought at the moment.
        public Cast.Tv Goal => order is { IsOver: false, Tv: not null } ? order.Tv : null;

        // The TVs that really show the page now.
        public Cast.Tv[] Shown => bridge.Server.Pages.Where(it => it.IsCast).Select(it => it.Address).Distinct().Select(At).ToArray();

        // A page that came back by itself after a restart of the game can belong to a TV that the search has not found yet.
        public Cast.Tv At(string address) => Known.TryGetValue(address, out Cast.Tv tv) ? tv : new Cast.Tv { Name = address, Address = address, Port = 8009 };

        // What there is to say about the newest order.
        public string State
        {
            get
            {
                if (order is not { Waits: true, IsOver: false })
                {
                    return order?.Text ?? "";
                }

                return Clock.NowMs - order.Begun < longWait
                    ? $"The TV does not accept anything yet. If it has just been switched on, that can take a few minutes. Still trying ({order.Time}). You can close this window meanwhile."
                    : $"The TV has not accepted anything for {order.Time}. If it was on before, pull its plug for ten seconds. Still trying. You can close this window meanwhile.";
            }
        }

        public void Show(Cast.Tv tv)
        {
            if (Goal?.Address != tv.Address) // pressing the same TV again does not help it
            {
                Begin(new Order { Tv = tv, Text = "Opening the page ..." }, Open);
            }
        }

        // Ends the attempts, and the page goes from every TV.
        public void Hide()
        {
            Begin(new Order { Text = "Stopping ..." }, Close);
        }

        // How an earlier order ended is of no interest in a new window.
        public void Forget()
        {
            order = order is { IsOver: true } ? null : order;
        }

        public void Cancel()
        {
            order?.Stop.Cancel();
        }

        // For the end of the game: a TV does not notice by itself that the game has gone. It would go on showing the page.
        public Task End()
        {
            Cancel();
            return Task.WhenAll(new[] { work }.Concat(Shown.Select(tv => Task.Run(() => TryStop(tv)))));
        }

        private void Begin(Order next, Action<Order> what)
        {
            Cancel();
            order = next;
            Task before = work;
            work = Task.Run(async () =>
            {
                await before; // two orders at once would disturb each other
                try
                {
                    what(next);
                }
                catch (Exception ex)
                {
                    next.Text = $"That did not work: {ex.GetBaseException().Message}";
                    bridge.Log($"cast: {ex}");
                }
                finally
                {
                    next.IsOver = true;
                }
            });
        }

        private void Open(Order mine)
        {
            Cast.Tv tv = mine.Tv;
            bool isTold = false; // the TV has been told to open the page
            double hearsSince = 0; // since when the TV has been hearing the order, although the page does not come
            string trouble = null;
            string lastProblem = null;
            int count = 0;
            while (!mine.Stop.IsCancellationRequested && Clock.NowMs - mine.Begun < patience && (hearsSince == 0 || Clock.NowMs - hearsSince < timeForTries))
            {
                count++;
                HashSet<Page> before = new(bridge.Server.Pages);
                string problem;
                try
                {
                    Cast.Open(tv, $"http://{bridge.Address}/", mine.Stop.Token, () =>
                    {
                        isTold = true;
                        hearsSince = hearsSince == 0 ? Clock.NowMs : hearsSince;
                        mine.Text = trouble == null ? "The TV is opening the page ..." : $"{trouble} Trying again ...";
                        mine.Waits = false;
                    });
                    Page page = WaitForPage(mine, before);
                    if (page != null)
                    {
                        page.IsCast = true;
                        bridge.Log($"cast: {tv.Name} shows the page, {mine.Time} after the order, try {count}");
                        return;
                    }

                    problem = "the page did not come or did not stay";
                    trouble = $"The TV was told to open the page, but the page did not come or did not stay. Perhaps a firewall blocks port {bridge.Server.Port}.";
                    mine.Text = trouble;
                }
                catch (Cast.RefusedException ex) // a TV that has just been switched on may still be without internet
                {
                    problem = ex.Message;
                    trouble = ex.Message;
                    mine.Text = trouble;
                }
                catch (Exception ex)
                {
                    problem = ex.GetBaseException().Message;
                    trouble = null;
                    hearsSince = 0;
                    mine.Text = "The TV did not accept anything. Is it switched on?";
                    mine.Waits = true;
                }

                if (problem != lastProblem && !mine.Stop.IsCancellationRequested)
                {
                    lastProblem = problem;
                    bridge.Log($"cast: {tv.Name}, try {count}: {problem}");
                }

                mine.Stop.Token.WaitHandle.WaitOne(2000);
            }

            if (isTold)
            {
                TryStop(tv); // nothing half done stays on the TV
            }

            if (mine.Stop.IsCancellationRequested)
            {
                mine.Text = "";
            }

            bridge.Log($"cast: {tv.Name}, {(mine.Stop.IsCancellationRequested ? "stopped" : "given up")} after {mine.Time}, {count} tries");
        }

        // Now and then a TV leaves the page at once and shows another input, so the page has to stay for a moment.
        private Page WaitForPage(Order mine, HashSet<Page> before)
        {
            double until = Clock.NowMs + timeForPage;
            while (Clock.NowMs < until && !mine.Stop.IsCancellationRequested)
            {
                Page page = bridge.Server.Pages.FirstOrDefault(it => !before.Contains(it) && (it.IsCast || it.Address == mine.Tv.Address));
                if (page != null)
                {
                    mine.Text = "";
                    if (!mine.Stop.Token.WaitHandle.WaitOne(3000) && bridge.Server.Pages.Contains(page))
                    {
                        return page;
                    }
                }

                mine.Stop.Token.WaitHandle.WaitOne(100);
            }

            return null;
        }

        private void Close(Order mine)
        {
            for (int count = 0; count < 3 && Shown.Length > 0 && !mine.Stop.IsCancellationRequested; count++)
            {
                Task.WaitAll(Shown.Select(tv => Task.Run(() => TryStop(tv))).ToArray());
                for (int i = 0; i < 30 && Shown.Length > 0; i++)
                {
                    Thread.Sleep(100);
                }
            }

            mine.Text = Shown.Length == 0 ? "" : "The TV does not accept the order to close the page. Leave it with the TV's remote control, for example with the Home key.";
        }

        private void TryStop(Cast.Tv tv)
        {
            try
            {
                Cast.Stop(tv);
                bridge.Log($"cast: the page is closed on {tv.Address}");
            }
            catch (Exception ex)
            {
                bridge.Log($"cast: the page could not be closed on {tv.Address}: {ex.GetBaseException().Message}");
            }
        }
    }
}
