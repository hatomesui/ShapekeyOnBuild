using System;
using System.Collections.Generic;
using UnityEngine;
using VRC.SDKBase;

namespace SuiSite.Tools
{
    /// <summary>
    /// シーン上ではシェイプキーを好きな値にしておき、アバターのビルド(アップロード)時だけ
    /// 指定したシェイプキーを決まった値(通常0)へ戻すためのコンポーネント。
    /// ビルド時に NDMF プラグインが値を適用し、このコンポーネント自体は削除される。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("SuiSite/Shapekey On Build")]
    public sealed class ShapekeyOnBuild : MonoBehaviour, IEditorOnly
    {
        [Tooltip("対象の Skinned Mesh Renderer。未設定なら同じ GameObject のものを使います。")]
        public SkinnedMeshRenderer targetRenderer;

        [Tooltip("ビルド時に値を戻すシェイプキー一覧")]
        public List<ResetTarget> targets = new List<ResetTarget>();

        public SkinnedMeshRenderer ResolveRenderer()
        {
            return targetRenderer != null ? targetRenderer : GetComponent<SkinnedMeshRenderer>();
        }

        private void Reset()
        {
            targetRenderer = GetComponent<SkinnedMeshRenderer>();
        }
    }

    [Serializable]
    public sealed class ResetTarget
    {
        public string shapekeyName = "";
        public float valueOnBuild;
    }
}
