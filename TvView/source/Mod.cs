using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TvView;
using UniInject;
using UnityEngine;
using UnityEngine.UIElements;

// Starts and ends the TV view and adds its button to the main menu.
public class TvViewMod : IOnLoadMod, IOnDisableMod, IOnModInstanceBecomesObsolete, ISceneMod
{
    [Inject] private ModObjectContext context;
    [Inject] private TvViewModSettings settings;
    [Inject] private Settings gameSettings;

    private Bridge bridge;
    private Cast.Tv shownOn;

    public void OnLoadMod()
    {
        bridge = Bridge.Create(context, settings, gameSettings);
        settings.Changed = bridge.SettingsChanged;
        settings.Address = () => bridge.Address;
        settings.ShowDialog = ShowDialog;
    }

    public void OnDisableMod()
    {
        bridge?.CloseOnTvs();
        End();
    }

    public void OnModInstanceBecomesObsolete() => End();

    private void End()
    {
        if (bridge != null)
        {
            bridge.End();
        }

        bridge = null;
    }

    public void OnSceneEntered(SceneEnteredContext scene)
    {
        if (bridge == null)
        {
            return;
        }

        // While a song begins again, "SingSceneControl.Instance" still gives the old scene, so the new scene itself is asked.
        bridge.EnterScene(scene.Scene,
            scene.Scene == EScene.SingScene ? scene.SceneInjector.GetValueForInjectionKey<SingSceneControl>() : null,
            scene.Scene == EScene.SingScene ? scene.SceneInjector.GetValueForInjectionKey<SingSceneData>() : null,
            scene.Scene == EScene.SongSelectScene ? scene.SceneInjector.GetValueForInjectionKey<SongSelectSceneControl>() : null);
        if (scene.Scene == EScene.SingScene)
        {
            PhonesAfterJumpBack.Repair(scene.SceneInjector.GetValueForInjectionKey<SongAudioPlayer>());
        }

        if (scene.Scene == EScene.MainScene)
        {
            AddButton(scene.SceneInjector.GetValueForInjectionKey<UIDocument>());
        }
    }

    private void AddButton(UIDocument document)
    {
        VisualElement settingsButton = document.rootVisualElement.Q("settingsButton");
        if (settingsButton == null || document.rootVisualElement.Q("tvViewButton") != null)
        {
            return;
        }

        Button button = new() { name = "tvViewButton" };
        button.AddToClassList("transparentButton");
        button.AddToClassList("circleButton");
        button.Add(new MaterialIcon { Icon = "cast" });
        button.RegisterCallbackButtonTriggered(_ => ShowDialog());
        settingsButton.parent.Insert(settingsButton.parent.IndexOf(settingsButton), button);
    }

    private async void ShowDialog()
    {
        MessageDialogControl dialog = DialogManager.Instance.CreateDialogControl(Translation.Of("Show the game on the TV"));
        int pages = bridge.Server.Pages.Length;
        dialog.Message = Translation.Of((pages > 0 ? $"The TV view is open on {pages} {(pages == 1 ? "screen" : "screens")}.\n\n" : "")
                                        + $"Open this address in the TV's browser and press OK there:\n{bridge.Address}\n\nOr choose a TV with Google Cast:");
        Label state = new("Looking for TVs ...") { style = { whiteSpace = WhiteSpace.Normal } };
        dialog.AddVisualElement(state);
        SlideToggle sound = new("Sound from the laptop, the TV stays silent") { style = { alignItems = Align.Center, marginTop = 12 } };
        sound.SetValueWithoutNotify(settings.IsTvSilent());
        sound.RegisterValueChangedCallback(evt =>
        {
            settings.Set(() => settings.soundFrom = evt.newValue ? "laptop" : "tv");
            bridge?.Log($"the sound comes from: {settings.soundFrom}");
        });
        dialog.AddVisualElement(sound);
        if (shownOn != null)
        {
            dialog.AddButton(Translation.Of($"Stop on {shownOn.Name}"), _ =>
            {
                Cast.Tv tv = shownOn;
                shownOn = null;
                Run(state, $"Stopping on {tv.Name} ...", "Stopped.", () => Cast.Stop(tv));
            });
        }

        dialog.AddButton(Translation.Of("Close"), _ => dialog.CloseDialog());
        try
        {
            List<Cast.Tv> found = await Task.Run(Cast.Find);
            state.text = found.Count > 0 ? "" : "No TV with Google Cast answers.";
            foreach (Cast.Tv tv in found.OrderBy(it => it.Name == settings.lastTv ? 0 : 1))
            {
                Button button = new() { text = tv.Name };
                button.RegisterCallbackButtonTriggered(_ => Show(state, tv));
                state.parent.Insert(state.parent.IndexOf(state), button);
            }
        }
        catch (Exception ex)
        {
            state.text = $"The search for TVs failed: {ex.Message}";
        }
    }

    private void Show(Label state, Cast.Tv tv)
    {
        settings.Set(() => settings.lastTv = tv.Name);
        shownOn = tv;
        Run(state, $"Opening the page on {tv.Name} ...", $"{tv.Name} has been told to open the page.", () => Cast.Open(tv, $"http://{bridge.Address}/"));
    }

    private async void Run(Label state, string before, string after, Action action)
    {
        state.text = before;
        try
        {
            await Task.Run(action);
            state.text = after;
            bridge?.Log($"cast: {after}");
        }
        catch (Exception ex)
        {
            Exception inner = ex.GetBaseException();
            state.text = $"That did not work: {inner.Message}";
            bridge?.Log($"cast: {inner}");
        }
    }
}
