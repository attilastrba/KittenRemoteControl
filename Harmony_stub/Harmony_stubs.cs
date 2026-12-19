using System;

namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
    public sealed class HarmonyPatch : Attribute
    {
    }

    public sealed class Harmony
    {
        public Harmony(string id) { Id = id; }

        public string Id { get; }

        public void PatchAll() { }

        public void UnpatchAll(string harmonyId) { }
    }
}
