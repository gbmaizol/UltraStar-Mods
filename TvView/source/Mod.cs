using TvView;
using UniInject;
using UnityEngine.UIElements;

// Starts and ends the TV view and adds its button to the main menu.
public class TvViewMod : IOnLoadMod, IOnDisableMod, IOnModInstanceBecomesObsolete, ISceneMod
{
    [Inject] private ModObjectContext context;
    [Inject] private TvViewModSettings settings;
    [Inject] private Settings gameSettings;

    private Bridge bridge;

    public void OnLoadMod()
    {
        bridge = Bridge.Create(context, settings, gameSettings);
        settings.Changed = bridge.SettingsChanged;
        settings.Address = () => bridge.Address;
        settings.ShowDialog = ShowDialog;
    }

    public void OnDisableMod()
    {
        bridge?.Casting.End();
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

    private void ShowDialog()
    {
        if (bridge != null)
        {
            _ = new CastWindow(bridge);
        }
    }
}
