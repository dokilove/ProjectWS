// SDWitch 머티리얼 3개에 ProjectWS/CharacterToon 을 적용하고 부위별 값을 넣는다
using UnityEngine; using UnityEditor; using System.Linq;
public static class SDWitchToon {
  public static string Run(){
    const string S="Assets/Shaders/CharacterToon.shader", D="Assets/Graphics/Character/SDWitch/SDWitch_"; AssetDatabase.ImportAsset(S,ImportAssetOptions.ForceUpdate); var sh=AssetDatabase.LoadAssetAtPath<Shader>(S);
    var msg=ShaderUtil.GetShaderMessages(sh); string r=string.Join("\n",msg.Select(m=>m.severity+" "+m.line+" "+m.message)); if(!sh||msg.Any(m=>m.severity.ToString()=="Error")) return "셰이더 오류\n"+r;
    foreach(var n in new[]{"Body","Face","Hair"}){ var m=AssetDatabase.LoadAssetAtPath<Material>(D+n+".mat"); var t=m.GetTexture("_BaseMap"); m.shader=sh; m.shaderKeywords=new string[0]; m.renderQueue=-1; m.SetTexture("_BaseMap",t); m.SetColor("_BaseColor",Color.white);
      bool f=n=="Face"; m.SetColor("_ShadeColor",f?new Color(.80f,.68f,.72f):n=="Hair"?new Color(.70f,.62f,.70f):new Color(.62f,.64f,.74f)); m.SetFloat("_ShadeThreshold",f?-1f:.05f); m.SetFloat("_ShadeSoftness",f?.08f:.04f); m.SetFloat("_ShadowOffset",f?1f:.12f);
      m.SetFloat("_RimStrength",f?0:.12f); m.SetColor("_OutlineColor",f?new Color(.55f,.36f,.34f):new Color(.34f,.27f,.28f)); m.SetFloat("_OutlineWidth",f?.0025f:.0035f); m.SetFloat("_OutlinePush",f?.05f:.01f); EditorUtility.SetDirty(m); }
    AssetDatabase.SaveAssets(); return "OK "+sh.name+" "+r; }
}
