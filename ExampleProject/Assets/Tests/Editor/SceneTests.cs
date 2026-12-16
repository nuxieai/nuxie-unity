using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace Nuxie.Unity.Example.Tests
{
    public sealed class SceneTests
    {
        [TestCase("SdkLab")]
        [TestCase("Gameplay")]
        public void SceneContainsWorkingLabController(string name)
        {
            var scene = EditorSceneManager.OpenScene("Assets/Scenes/" + name + ".unity");
            var objects = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true)).Select(t => t.gameObject).ToArray();
            Assert.That(objects.Sum(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount), Is.Zero);
            Assert.That(objects.SelectMany(o => o.GetComponents<MonoBehaviour>()).Any(b => b != null && b.GetType().FullName == "Nuxie.Unity.Samples.SdkLab"), Is.True);
        }
    }
}
