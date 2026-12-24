using UnityEngine;

namespace FightHost
{
    public sealed class Route
    {
        public readonly string Name;
        public readonly string Version;
        readonly bool _packs;
        byte[] _library, _rules;

        public Route(string name, string version, bool packs)
        {
            Name = name;
            Version = version;
            _packs = packs;
        }

        public static readonly Route[] All =
        {
            new Route("automatic", "written", false),
            new Route("fused", "fused", true),
            new Route("fused-exact", "fused", false),
        };

        public string Expected => Resources.Load<TextAsset>(Version + "-expected").text;

        public IFight Create(Shape shape)
        {
            _library ??= Resources.Load<TextAsset>(Version + "-library").bytes;
            _rules ??= Resources.Load<TextAsset>(Version + "-rules").bytes;
            return Version == "fused" ? new FightFused.FightWorld(_library, _rules, shape, _packs) : (IFight)new Fight.FightWorld(_library, _rules, shape, _packs);
        }
    }
}
