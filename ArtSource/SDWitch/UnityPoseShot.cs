using UnityEngine; using UnityEditor; using UnityEditor.SceneManagement; using UnityEngine.Rendering.Universal; using UnityEngine.Playables; using UnityEngine.Animations; using System.IO; using System.Linq; using System.Text;
public static class Shot {
  public static string Run(string outp){
    const string D="Assets/Graphics/Character/SDWitch/", C="Assets/Graphics/Character/CharBase/"; var sb=new StringBuilder();
    var sc=EditorSceneManager.NewPreviewScene(); const int N=560; var rt=new RenderTexture(N,N,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB); rt.antiAliasing=1; Texture2D sheet=null;
    try{
      var go=(GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(D+"SDWitch.fbx")); EditorSceneManager.MoveGameObjectToScene(go,sc);
      foreach(var r in go.GetComponentsInChildren<SkinnedMeshRenderer>()) { r.updateWhenOffscreen=true; sb.AppendLine(r.name+" tris "+r.sharedMesh.triangles.Length/3+" verts "+r.sharedMesh.vertexCount+" bones "+r.bones.Length+" mat "+r.sharedMaterial.name+"/"+r.sharedMaterial.shader.name+" b "+r.bounds.min.ToString("F2")+r.bounds.max.ToString("F2")); }
      var an=go.GetComponent<Animator>(); if(!an) an=go.AddComponent<Animator>(); an.applyRootMotion=false;
      var lg=new GameObject("L"); EditorSceneManager.MoveGameObjectToScene(lg,sc); var l=lg.AddComponent<Light>(); l.type=LightType.Directional; l.intensity=.85f; lg.transform.rotation=Quaternion.Euler(35,200,0);
      var l2g=new GameObject("L2"); EditorSceneManager.MoveGameObjectToScene(l2g,sc); var l2=l2g.AddComponent<Light>(); l2.type=LightType.Directional; l2.intensity=.3f; l2g.transform.rotation=Quaternion.Euler(20,40,0);
      var cg=new GameObject("C"); EditorSceneManager.MoveGameObjectToScene(cg,sc); var cam=cg.AddComponent<Camera>(); cam.scene=sc; cam.orthographic=true; cam.orthographicSize=.88f; cam.clearFlags=CameraClearFlags.SolidColor; cam.backgroundColor=new Color(.35f,.62f,.72f); cam.targetTexture=rt; cam.cameraType=CameraType.Preview; cam.nearClipPlane=.1f; cam.farClipPlane=20;
      var shots=new (string,float)[]{("",0),("idle_01",.5f),("run_01",.25f),("run_01",.75f),("runBack_01",.3f),("runLeft_01",.3f),("runRight_01",.3f),("attack_01",.5f),("dodge_01",.4f),("meleeAttack_01",.5f),("reload_01",.4f),("meleeAttack_01",.9f)};
      const int K=6; sheet=new Texture2D(N*K,N*4,TextureFormat.RGB24,false); int i=0;
      foreach(var (n,f) in shots){
        if(n!=""){ var k=AssetDatabase.LoadAllAssetsAtPath(D+"SDWitch@"+n+".fbx").OfType<AnimationClip>().First(x=>!x.name.StartsWith("__")); k.SampleAnimation(go,k.length*f); if(i<3||i==9) { var pv=go.GetComponentsInChildren<Transform>().First(t=>t.name=="Bip001 Pelvis"); var tt=go.GetComponentsInChildren<Transform>().First(t=>t.name=="Bip001 L Toe0"); sb.AppendLine(n+" pelvis "+pv.position.ToString("F3")+" toe "+tt.position.ToString("F3")); } }
        var bk=new System.Collections.Generic.List<GameObject>(); foreach(var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(true)){ var ms=new Mesh(); r.enabled=true; r.BakeMesh(ms,true); r.enabled=false; var b=new GameObject("b"); EditorSceneManager.MoveGameObjectToScene(b,sc); b.transform.SetPositionAndRotation(r.transform.position,r.transform.rotation); b.transform.localScale=r.transform.lossyScale; b.AddComponent<MeshFilter>().sharedMesh=ms; b.AddComponent<MeshRenderer>().sharedMaterial=r.sharedMaterial; bk.Add(b);} for(int v=0;v<2;v++){ var rot=Quaternion.Euler(8,v==0?180-15:180+130,0); cg.transform.rotation=rot; cg.transform.position=new Vector3(0,.72f,0)-rot*Vector3.forward*6; cam.Render(); RenderTexture.active=rt; int col=(i%3)*2+v,row=3-i/3; sheet.ReadPixels(new Rect(0,0,N,N),col*N,row*N); }
        foreach(var b in bk){ Object.DestroyImmediate(b.GetComponent<MeshFilter>().sharedMesh); Object.DestroyImmediate(b);} 
        i++;
      }
      RenderTexture.active=null; sheet.Apply(); File.WriteAllBytes(outp,sheet.EncodeToPNG());
    } finally { EditorSceneManager.ClosePreviewScene(sc); rt.Release(); Object.DestroyImmediate(rt); if(sheet) Object.DestroyImmediate(sheet); }
    return sb.ToString();
  }
}
