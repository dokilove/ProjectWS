// Player_SDTest 를 복사해 모델만 SDWitch 로 바꾼 Player_SDWitch.prefab 을 만든다 (원본 프리팹·컨트롤러는 수정하지 않음)
using UnityEngine; using UnityEditor; using UnityEditor.Animations; using System.Linq; using System.Text; using System.Collections.Generic;
public static class SDWitchPrefab {
  const string D="Assets/Graphics/Character/SDWitch/", SRC="Assets/Prefabs/Player/Player_SDTest.prefab", DST="Assets/Prefabs/Player/Player_SDWitch.prefab", AC="Assets/AnimationResources/AnimationController/PlayerAnimController", OC="Assets/AnimationResources/AnimationController/PlayerAnimController_SDWitch.overrideController";
  public static string Run(float weaponScale){
    var sb=new StringBuilder(); var ac=AssetDatabase.LoadAssetAtPath<AnimatorController>(AC+".controller"); var sd=AssetDatabase.LoadAssetAtPath<AnimatorController>(AC+"_SDTest.controller");
    sb.AppendLine("SDTest 에만 있는 파라미터: "+string.Join(",",sd.parameters.Select(p=>p.name).Except(ac.parameters.Select(p=>p.name))));
    var oc=AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(OC); if(!oc){ oc=new AnimatorOverrideController(ac); AssetDatabase.CreateAsset(oc,OC); }
    var l=new List<KeyValuePair<AnimationClip,AnimationClip>>(); oc.GetOverrides(l);
    oc.ApplyOverrides(l.Select(k=>new KeyValuePair<AnimationClip,AnimationClip>(k.Key,AssetDatabase.LoadAllAssetsAtPath(D+"SDWitch@"+k.Key.name+".fbx").OfType<AnimationClip>().FirstOrDefault(c=>!c.name.StartsWith("__")))).ToList());
    oc.GetOverrides(l); foreach(var k in l) sb.AppendLine("  "+k.Key.name+" -> "+(k.Value?AssetDatabase.GetAssetPath(k.Value):"없음")); EditorUtility.SetDirty(oc); AssetDatabase.SaveAssets();
    if(!AssetDatabase.LoadAssetAtPath<GameObject>(DST)) AssetDatabase.CopyAsset(SRC,DST);
    var r=PrefabUtility.LoadPrefabContents(DST);
    try{
      var old=r.transform.Find("Marie_win"); int layer=old?old.gameObject.layer:r.layer; Mesh wm=null; Material[] mats=null;
      var cb=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player/Player.prefab").GetComponentsInChildren<MeshFilter>(true).First(m=>m.name=="Weapon"); wm=cb.sharedMesh; mats=cb.GetComponent<MeshRenderer>().sharedMaterials;
      foreach(var n in new[]{"Marie_win","CharBase_01","SDWitch"}){ var t=r.transform.Find(n); if(t) Object.DestroyImmediate(t.gameObject); }
      var g=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(D+"SDWitch.fbx"),r.transform); g.name="SDWitch"; g.transform.localPosition=new Vector3(0,-1,0); g.transform.localRotation=Quaternion.identity; g.transform.localScale=Vector3.one;
      var ca=g.GetComponent<Animator>(); if(ca) Object.DestroyImmediate(ca);
      foreach(var t in g.GetComponentsInChildren<Transform>(true)) t.gameObject.layer=layer;
      var w=new GameObject("Weapon"){layer=layer}; w.transform.SetParent(g.GetComponentsInChildren<Transform>().First(t=>t.name=="Bip001 Prop1"),false); w.transform.localEulerAngles=new Vector3(0,0,270); w.transform.localScale=Vector3.one*weaponScale; w.AddComponent<MeshFilter>().sharedMesh=wm; w.AddComponent<MeshRenderer>().sharedMaterials=mats; sb.AppendLine("weapon "+wm.bounds.size.ToString("F2"));
      var an=r.GetComponent<Animator>(); an.runtimeAnimatorController=oc; an.avatar=AssetDatabase.LoadAllAssetsAtPath(D+"SDWitch.fbx").OfType<Avatar>().First();
      PrefabUtility.SaveAsPrefabAsset(r,DST,out bool ok); sb.AppendLine("saved "+ok);
      int miss=0; foreach(var m in r.GetComponentsInChildren<Component>(true)) if(!m) miss++; else { var it=new SerializedObject(m).GetIterator(); while(it.NextVisible(true)) if(it.propertyType==SerializedPropertyType.ObjectReference&&!it.objectReferenceValue&&it.objectReferenceInstanceIDValue!=0) sb.AppendLine("끊긴 참조 "+m.name+"."+it.propertyPath); } sb.AppendLine("missing scripts "+miss);
    } finally { PrefabUtility.UnloadPrefabContents(r); }
    return sb.ToString();
  }
}
