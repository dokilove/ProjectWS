using UnityEngine; using UnityEditor; using System.IO; using System.Linq; using System.Collections.Generic; using System.Text;
public static class SDWitchSetup {
  const string D="Assets/Graphics/Character/SDWitch/", C="Assets/Graphics/Character/CharBase/";
  public static string Run(){
    var sb=new StringBuilder(); AssetDatabase.Refresh();
    var src=AssetDatabase.LoadAssetAtPath<Material>(C+"CharBase_mat.mat"); sb.AppendLine("shader "+src.shader.name);
    var mi=(ModelImporter)AssetImporter.GetAtPath(D+"SDWitch.fbx"); mi.animationType=ModelImporterAnimationType.Generic; mi.avatarSetup=ModelImporterAvatarSetup.CreateFromThisModel; mi.importAnimation=false;
    foreach(var n in new[]{"Body","Face","Hair"}){
      var p=D+"SDWitch_"+n+".mat"; var m=AssetDatabase.LoadAssetAtPath<Material>(p);
      if(m==null){ m=new Material(src.shader); AssetDatabase.CreateAsset(m,p); }
      var t=AssetDatabase.LoadAssetAtPath<Texture2D>(D+"SDWitch_"+n+".png"); m.SetTexture("_BaseMap",t); m.SetTexture("_MainTex",t); m.SetColor("_BaseColor",Color.white); m.SetFloat("_Smoothness",0f); m.SetFloat("_Metallic",0f); EditorUtility.SetDirty(m);
      mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material),"SDWitch_"+n),m);
    }
    AssetDatabase.SaveAssets(); mi.SaveAndReimport();
    var av=AssetDatabase.LoadAllAssetsAtPath(D+"SDWitch.fbx").OfType<Avatar>().FirstOrDefault(); sb.AppendLine("avatar "+(av?av.isValid.ToString():"none"));
    foreach(var f in Directory.GetFiles(D,"SDWitch@*.fbx")){
      var n=Path.GetFileNameWithoutExtension(f).Split('@')[1]; var a=(ModelImporter)AssetImporter.GetAtPath(D+"SDWitch@"+n+".fbx"); var s=(ModelImporter)AssetImporter.GetAtPath(C+"CharBase_01@"+n+".fbx");
      a.preserveHierarchy=true; a.animationType=ModelImporterAnimationType.Generic; a.avatarSetup=ModelImporterAvatarSetup.CopyFromOther; a.sourceAvatar=av; a.materialImportMode=ModelImporterMaterialImportMode.None; a.SaveAndReimport();
      var sc=(s.clipAnimations.Length>0?s.clipAnimations:s.defaultClipAnimations)[0]; var dc=a.defaultClipAnimations; var c=dc[0]; c.name=n; c.loopTime=sc.loopTime; c.loopPose=sc.loopPose; c.wrapMode=sc.wrapMode;
      sb.AppendLine(n+" src "+sc.firstFrame+"-"+sc.lastFrame+" loop "+sc.loopTime+" ev "+sc.events.Length+" / dst "+c.firstFrame+"-"+c.lastFrame);
      a.clipAnimations=new[]{c}; a.SaveAndReimport();
      var k=AssetDatabase.LoadAllAssetsAtPath(D+"SDWitch@"+n+".fbx").OfType<AnimationClip>().First(x=>!x.name.StartsWith("__")); var o=AssetDatabase.LoadAllAssetsAtPath(C+"CharBase_01@"+n+".fbx").OfType<AnimationClip>().First(x=>!x.name.StartsWith("__")); sb.AppendLine("   len "+k.length+" vs "+o.length);
    }
    return sb.ToString();
  }
}
