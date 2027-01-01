using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine.UIElements;

namespace TvView
{
    // The window behind the Cast symbol. As long as it is open, it goes on looking for TVs and tells what is true of each of them at the moment.
    internal sealed class CastWindow
    {
        private readonly Bridge bridge;
        private readonly Casting casting;
        private readonly MessageDialogControl dialog;
        private readonly VisualElement list = new();
        // As wide as the text above it and with room for three lines, so that the window keeps its size.
        private readonly Label state = new() { style = { whiteSpace = WhiteSpace.Normal, maxWidth = 388, minHeight = 54 } };
        private readonly Button stop;
        private readonly Button close;
        private readonly Dictionary<string, Button> rows = new(); // by the address of the TV
        private readonly Dictionary<string, bool> accepts = new();
        private string search = "Looking for TVs ...";
        private int pages = -1;

        public CastWindow(Bridge bridge)
        {
            this.bridge = bridge;
            casting = bridge.Casting;
            casting.Forget();
            dialog = DialogManager.Instance.CreateDialogControl(Translation.Of("Show the game on the TV"));
            dialog.AddVisualElement(list);
            dialog.AddVisualElement(state);
            SlideToggle sound = new("Sound from the laptop, the TV stays silent") { style = { alignItems = Align.Center, marginTop = 12 } };
            sound.SetValueWithoutNotify(bridge.Settings.IsTvSilent());
            sound.RegisterValueChangedCallback(evt =>
            {
                bridge.Settings.Set(() => bridge.Settings.soundFrom = evt.newValue ? "laptop" : "tv");
                bridge.Log($"the sound comes from: {bridge.Settings.soundFrom}");
            });
            dialog.AddVisualElement(sound);
            stop = dialog.AddButton(Translation.Of("Stop"), _ =>
            {
                casting.Hide();
                Refresh();
            });
            close = dialog.AddButton(Translation.Of("Close"), _ => dialog.CloseDialog());
            Refresh();
            state.schedule.Execute(Refresh).Every(200);
            Search();
        }

        private void Add(string address)
        {
            if (rows.ContainsKey(address))
            {
                return;
            }

            Button button = new();
            button.RegisterCallbackButtonTriggered(_ =>
            {
                Cast.Tv tv = casting.At(address);
                bridge.Settings.Set(() => bridge.Settings.lastTv = tv.Name);
                casting.Show(tv);
                Refresh();
            });
            list.Insert(casting.At(address).Name == bridge.Settings.lastTv ? 0 : list.childCount, button);
            rows[address] = button;
        }

        private void Refresh()
        {
            int count = bridge.Server.Pages.Length;
            if (count != pages)
            {
                pages = count;
                dialog.Message = Translation.Of((count > 0 ? $"The TV view is open on {count} {(count == 1 ? "screen" : "screens")}.\n\n" : "")
                                                + $"Open this address in the TV's browser and press OK there:\n{bridge.Address}\n\nOr choose a TV with Google Cast:");
            }

            string goal = casting.Goal?.Address;
            Cast.Tv[] shown = casting.Shown;
            foreach (string address in shown.Select(it => it.Address).Append(goal).Where(it => it != null))
            {
                Add(address);
            }

            foreach ((string address, Button button) in rows)
            {
                string now = shown.Any(it => it.Address == address) ? "shows the game"
                    : address == goal ? "opening ..."
                    : !accepts.TryGetValue(address, out bool isReady) ? "checking ..."
                    : isReady ? "ready" : "off or still starting";
                button.text = $"{casting.At(address).Name} ({now})";
            }

            stop.text = shown.Length > 0 ? $"Stop on {string.Join(", ", shown.Select(it => it.Name))}" : "Stop trying";
            bool canStop = shown.Length > 0 || goal != null;
            if (!canStop && stop.focusController?.focusedElement == stop)
            {
                close.Focus();
            }

            stop.style.display = canStop ? DisplayStyle.Flex : DisplayStyle.None;
            state.text = casting.State.Length > 0 ? casting.State : search;
        }

        private async void Search()
        {
            while (state.panel != null)
            {
                try
                {
                    foreach (Cast.Tv tv in await Task.Run(Cast.Find))
                    {
                        casting.Known[tv.Address] = tv;
                        Add(tv.Address);
                    }

                    search = rows.Count > 0 ? "" : "No TV with Google Cast answers. Is it switched on? Still looking ...";
                    // The list comes from the memory of the network, so each TV is asked. Those that are being used are left alone.
                    string[] asked = rows.Keys.Where(it => it != casting.Goal?.Address && casting.Shown.All(tv => tv.Address != it)).ToArray();
                    bool[] answers = await Task.WhenAll(asked.Select(it => Task.Run(() => Cast.Accepts(casting.At(it)))));
                    for (int i = 0; i < asked.Length; i++)
                    {
                        accepts[asked[i]] = answers[i];
                    }
                }
                catch (Exception ex)
                {
                    search = $"The search for TVs failed: {ex.Message}";
                }

                await Task.Delay(2000);
            }
        }
    }
}
