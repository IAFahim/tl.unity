using UnityEditor;
using UnityEngine.UIElements;

namespace Tl.Unity.Editor
{
    static class TlProjectSettingsProvider
    {
        [SettingsProvider]
        static SettingsProvider Create()
        {
            return new SettingsProvider("Project/Tl", SettingsScope.Project)
            {
                label = "Tl",
                activateHandler = (search, root) =>
                {
                    var field = new IntegerField("Ticks per second") { value = (int)TlProjectSettings.instance.TicksPerSecond, tooltip = "How many simulation ticks the game runs per second. Timeline clips are rounded to ticks when they bake." };
                    field.RegisterValueChangedCallback(change => TlProjectSettings.instance.SetTicksPerSecond(change.newValue));
                    root.Add(new Label("Tl") { style = { unityFontStyleAndWeight = UnityEngine.FontStyle.Bold, fontSize = 19, marginBottom = 8, marginLeft = 9, marginTop = 2 } });
                    root.Add(field);
                    root.Add(new Label("Channel names") { style = { unityFontStyleAndWeight = UnityEngine.FontStyle.Bold, marginTop = 12, marginLeft = 9 } });
                    var problem = new HelpBox(string.Empty, HelpBoxMessageType.Warning) { style = { display = DisplayStyle.None } };
                    root.Add(problem);
                    for (var i = 1; i <= TlProjectSettings.ChannelCount; i++)
                    {
                        var channel = i;
                        var name = new TextField("Channel " + channel) { value = TlProjectSettings.instance.ChannelName(channel), isDelayed = true, tooltip = "The name written to JSON and shown in the Timeline Channel menu. Empty means the number." };
                        name.RegisterValueChangedCallback(change =>
                        {
                            if (TlProjectSettings.instance.TrySetChannelName(channel, change.newValue, out var error))
                            {
                                problem.style.display = DisplayStyle.None;
                                name.SetValueWithoutNotify(TlProjectSettings.instance.ChannelName(channel));
                                return;
                            }
                            problem.text = error;
                            problem.style.display = DisplayStyle.Flex;
                            name.SetValueWithoutNotify(TlProjectSettings.instance.ChannelName(channel));
                        });
                        root.Add(name);
                    }
                    root.Add(new Label("Params") { tooltip = "Values a clip field can take per entity instead of its baked number, for example jump_height. A host such as sv fills them; a clip shows them with the chain button.", style = { unityFontStyleAndWeight = UnityEngine.FontStyle.Bold, marginTop = 12, marginLeft = 9 } });
                    var paramProblem = new HelpBox(string.Empty, HelpBoxMessageType.Warning) { style = { display = DisplayStyle.None } };
                    root.Add(paramProblem);
                    var list = new VisualElement();
                    root.Add(list);
                    void Rows()
                    {
                        list.Clear();
                        foreach (var param in TlProjectSettings.instance.Params)
                        {
                            var named = param.Name;
                            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                            var type = new EnumField(named, param.Type) { style = { flexGrow = 1 } };
                            type.RegisterValueChangedCallback(change => TlProjectSettings.instance.SetParamType(named, (global::Tl.ParamType)change.newValue));
                            row.Add(type);
                            row.Add(new Button(() => { TlProjectSettings.instance.RemoveParam(named); Rows(); }) { text = "Remove", tooltip = "Clips chained to " + named + " play their baked value after the next bake." });
                            list.Add(row);
                        }
                    }
                    Rows();
                    var add = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                    var newName = new TextField("New param") { style = { flexGrow = 1 }, tooltip = "a to z, 0 to 9 and _, like jump_height" };
                    var newType = new EnumField(global::Tl.ParamType.Float);
                    add.Add(newName);
                    add.Add(newType);
                    add.Add(new Button(() =>
                    {
                        if (TlProjectSettings.instance.TryAddParam(newName.value, (global::Tl.ParamType)newType.value, out var error))
                        {
                            paramProblem.style.display = DisplayStyle.None;
                            newName.SetValueWithoutNotify(string.Empty);
                            Rows();
                            return;
                        }
                        paramProblem.text = error;
                        paramProblem.style.display = DisplayStyle.Flex;
                    }) { text = "Add" });
                    root.Add(add);
                },
                keywords = new[] { "Tl", "Ticks", "Tick rate", "Timeline", "Params", "Chain" },
            };
        }
    }
}
