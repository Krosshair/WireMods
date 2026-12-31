using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The export trimmed the empty border off some sprites, which stretches them over their whole box.
// This draws them back where the game's padding puts them.
public class Pad : BaseMeshEffect
{
    public static readonly Dictionary<string, float[]> Table = new Dictionary<string, float[]>();

    public override void ModifyMesh(VertexHelper vh)
    {
        var image = graphic as Image;
        var sprite = image ? image.overrideSprite : null;
        if (!sprite || !Table.TryGetValue(sprite.name, out var p)) return;
        var r = graphic.rectTransform.rect;
        var v = new UIVertex();
        for (int i = 0; i < vh.currentVertCount; i++)
        {
            vh.PopulateUIVertex(ref v, i);
            v.position.x = r.x + r.width * p[2] / p[0] + (v.position.x - r.x) * (p[0] - p[2] - p[4]) / p[0];
            v.position.y = r.y + r.height * p[3] / p[1] + (v.position.y - r.y) * (p[1] - p[3] - p[5]) / p[1];
            vh.SetUIVertex(v, i);
        }
    }
}
