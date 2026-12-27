using System;
using UnityEngine;

/// <summary>Objects that point at each other. In a file of its own, because Unity finds the script of an asset by that name.</summary>
internal class McpCircleOfTests : ScriptableObject
{
    [Serializable]
    public class Link
    {
        public UnityEngine.Object asset;
        [SerializeReference] public Link next;
    }

    [SerializeReference] public Link first;
}
