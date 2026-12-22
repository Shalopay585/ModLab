using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ModLab
{
    // Persistent, non-interactive game HUD. The protected supervisor renders separately.
    internal sealed class GameplayHud
    {
        readonly Canvas canvas;
        readonly List<TextMeshProUGUI> rows=new List<TextMeshProUGUI>();
        int visible;
        readonly Sprite plate;
        static Sprite Surface() {
            const int n=48;
            var tex=new Texture2D(n,n,TextureFormat.RGBA32,false);
            tex.wrapMode=TextureWrapMode.Clamp;
            for(int y=0;y<n;y++) for(int x=0;x<n;x++) {
                float dx=Mathf.Max(0,Mathf.Abs(x-23.5f)-12), dy=Mathf.Max(0,Mathf.Abs(y-23.5f)-12);
                float r=Mathf.Sqrt(dx*dx+dy*dy);
                var c=Color.Lerp(new Color(.035f,.047f,.06f,.96f),new Color(.064f,.16f,.17f,.95f),y/47f);
                if(r>10.2f)c=new Color(.37f,.72f,.72f,.65f);
                c.a*=Mathf.Clamp01(12-r);
                tex.SetPixel(x,y,c);
            }
            tex.Apply(false,true);
            return Sprite.Create(tex,new Rect(0,0,n,n),Vector2.one*.5f,100,0,SpriteMeshType.FullRect,new Vector4(14,14,14,14));
        }
        public GameplayHud(Transform parent) {
            var obj=new GameObject("Gameplay HUD",typeof(RectTransform),typeof(Canvas));
            obj.transform.SetParent(parent,false);
            canvas=obj.GetComponent<Canvas>();
            canvas.renderMode=RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder=10;
            canvas.pixelPerfect=true;
            plate=Surface();
        }
        public void Begin() {
            visible=0;
            canvas.scaleFactor=Mathf.Clamp(Screen.height/1080f,.88f,1.5f);
        }
        public void Line(string message) {
            if(string.IsNullOrWhiteSpace(message)) return;
            if(visible==rows.Count) {
                var panel=new GameObject("Status",typeof(RectTransform),typeof(Image));
                var bounds=(RectTransform)panel.transform;
                bounds.SetParent(canvas.transform,false);
                bounds.anchorMin=bounds.anchorMax=bounds.pivot=Vector2.one;
                bounds.anchoredPosition=new Vector2(-18,-20-51*visible);
                bounds.sizeDelta=new Vector2(Mathf.Min(368,Screen.width/canvas.scaleFactor-36),44);
                var background=panel.GetComponent<Image>();
                background.sprite=plate;
                background.type=Image.Type.Sliced;
                var accent=new GameObject("Signal",typeof(RectTransform),typeof(Image)).GetComponent<Image>();
                accent.rectTransform.SetParent(bounds,false);
                accent.rectTransform.anchorMin=accent.rectTransform.anchorMax=new Vector2(0,.5f);
                accent.rectTransform.sizeDelta=new Vector2(3,18);
                accent.rectTransform.anchoredPosition=new Vector2(14,0);
                accent.color=new Color(.28f,.88f,.83f);
                accent.raycastTarget=false;
                background.raycastTarget=false;
                var text=new GameObject("Label",typeof(RectTransform),typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
                var rect=text.rectTransform;
                rect.SetParent(bounds,false);
                rect.anchorMin=Vector2.zero;
                rect.anchorMax=Vector2.one;
                rect.offsetMin=new Vector2(27,0);
                rect.offsetMax=new Vector2(-13,0);
                text.fontSize=16;
                text.characterSpacing=1.2f;
                text.alignment=TextAlignmentOptions.MidlineLeft;
                text.richText=false;
                text.raycastTarget=false;
                text.textWrappingMode=TextWrappingModes.NoWrap;
                text.overflowMode=TextOverflowModes.Ellipsis;
                text.color=new Color(.88f,.98f,1);
                rows.Add(text);
            }
            var label=rows[visible++];
            if(!label.transform.parent.gameObject.activeSelf) label.transform.parent.gameObject.SetActive(true);
            if(label.text!=message) label.text=message;
        }
        public void End() {
            for(int i=visible;i<rows.Count;i++) rows[i].transform.parent.gameObject.SetActive(false);
            canvas.enabled=visible>0;
        }
    }
}
