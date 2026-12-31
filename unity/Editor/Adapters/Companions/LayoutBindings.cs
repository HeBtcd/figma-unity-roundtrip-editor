using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using static F2U.LayoutRules;
using UnityEngine;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Facts = System.Collections.Generic.IReadOnlyDictionary<string, object>;

namespace F2U
{
    sealed class LayoutBindings : RoundtripCompanion<MonoBehaviour>, IRoundtripBindingProvider
    {
        static readonly string[] GridFields={"mFixedRowOrColumnCount","mItemSize.x","mItemSize.y","mItemPadding.x","mItemPadding.y"};

        static RoundtripBinding Flow(string guid,bool vertical,bool wrap=false) =>
            new RoundtripBinding(guid,"layoutMode",p=>ReadFlow(p,vertical,wrap),
                (_,f)=>WriteFlow(f,vertical,wrap),
                (wrap ? new[]{"m_spacing.x","m_spacing.y","m_ChildAlignment"} : new[]{"m_Spacing","m_ChildAlignment"}).Concat(Box).ToArray());

        static IEnumerable<RoundtripWrite> ItemSize(SerializedObject so,Facts values)
        {
            var component=(MonoBehaviour)so.targetObject;
            var slots=so.FindProperty("mItemPrefabDataList");
            var desired=new Vector2((float)Number(values,"mItemSize.x"),(float)Number(values,"mItemSize.y"));
            if(slots.arraySize<1)throw Invalid("网格缺少模板");
            var unique=new HashSet<GameObject>();
            for(int index=0;index<slots.arraySize;index++)
            {
                var slot=slots.GetArrayElementAtIndex(index);
                if(!(slot.FindPropertyRelative("mItemPrefab").objectReferenceValue is GameObject item) ||
                    !unique.Add(item) || !(item.transform is RectTransform rect) || rect.anchorMin!=rect.anchorMax)
                    throw Invalid("网格需要独立的固定尺寸模板");
                if(rect.sizeDelta==desired)continue;
                var old=so.FindProperty("mItemSize").vector2Value;
                if(component.transform.parent==null || rect.parent!=component.transform.parent ||
                    rect==component.transform || AssetDatabase.GetAssetPath(component)!=AssetDatabase.GetAssetPath(item)
                    || rect.sizeDelta!=old || rect.localScale!=Vector3.one)
                    throw Invalid("子项不在本层或已有独立尺寸");
                foreach(var other in rect.root.GetComponentsInChildren(component.GetType(),true))
                {
                    if(other==component)continue;
                    using var check=new SerializedObject(other);
                    var items=check.FindProperty("mItemPrefabDataList");
                    for(int i=0;i<items.arraySize;i++)
                        if(items.GetArrayElementAtIndex(i).FindPropertyRelative("mItemPrefab").objectReferenceValue==item)
                            throw Invalid("其他网格也在使用此模板");
                }
                yield return new RoundtripWrite(rect,"m_SizeDelta.x",p=>p.floatValue=desired.x);
                yield return new RoundtripWrite(rect,"m_SizeDelta.y",p=>p.floatValue=desired.y);
            }
        }

        static Map WriteList(SerializedObject so,Facts f)
        {
            var direction=so.FindProperty("mArrangeType").intValue;
            var slots=so.FindProperty("mItemPrefabDataList");
            if(slots.arraySize==0 || direction!=0 && direction!=2)throw Invalid("列表缺少模板或方向相反");
            if(slots.arraySize>1)
            {
                var gap=slots.GetArrayElementAtIndex(0).FindPropertyRelative("mPadding").floatValue;
                var seen=new HashSet<GameObject>();
                for(int i=0;i<slots.arraySize;i++)
                {
                    var slot=slots.GetArrayElementAtIndex(i);
                    if(!(slot.FindPropertyRelative("mItemPrefab").objectReferenceValue is GameObject item) ||
                       !seen.Add(item) || slot.FindPropertyRelative("mPadding").floatValue!=gap)
                        throw Invalid("列表模板不唯一或存在独立间距");
                }
            }
            Require(f,direction==0,false);
            return new Map {["mItemPrefabDataList.Array.data[0].mPadding"]=Number(f,"itemSpacing")};
        }

        static IEnumerable<RoundtripWrite> ListGaps(SerializedObject so,Facts values)
        {
            var count=so.FindProperty("mItemPrefabDataList").arraySize;
            var gap=(float)Number(values,"mItemPrefabDataList.Array.data[0].mPadding");
            for(int i=1;i<count;i++)
                yield return new RoundtripWrite(so.targetObject,$"mItemPrefabDataList.Array.data[{i}].mPadding",p=>p.floatValue=gap);
        }

        static Map WriteLabelFit(SerializedObject so,Facts facts)
        {
            var owner=(Component)so.targetObject;
            var mesh=so.FindProperty("m_textMesh").objectReferenceValue as Component;
            if(!mesh||mesh.gameObject!=owner.gameObject||!(owner.transform is RectTransform rt)||rt.anchorMin!=rt.anchorMax)
                throw Invalid("文本引用或拉伸锚点");
            return new Map {["m_Enabled"]=facts.At("textAutoResize").Str() switch {
                "WIDTH_AND_HEIGHT"=>true,"NONE"=>false,_=>throw Invalid("仅支持双轴自适应或固定尺寸")
            }};
        }

        static Map WritePicker(SerializedObject so,Facts f)
        {
            var scroll=so.FindProperty("m_ScrollRect").objectReferenceValue as UnityEngine.UI.ScrollRect;
            if(!scroll || scroll.content!=((Component)so.targetObject).transform || scroll.horizontal==scroll.vertical)
                throw Invalid("滚轮内容或轴向");
            Require(f,!scroll.horizontal,false);
            return new Map {["m_Spacing"]=Number(f,"itemSpacing")};
        }

        public IEnumerable<RoundtripBinding> Bindings
        {
            get
            {
                yield return Flow("30649d3a9faa99c48a7b1166b86bf2a0",false);
                yield return Flow("59f8146938fff824cb5fd77236b75775",true);
                yield return Flow("e29513513464c6340b0efa77f6224a33",false,true);
                yield return new RoundtripBinding("8a8695521f0d02e499659fee002a26c2","layoutMode",p=>ReadGrid(p,false),
                    (so,f)=>WriteGrid(f,false,so.FindProperty("m_StartCorner").intValue,so.FindProperty("m_Constraint").intValue,
                        so.FindProperty("m_StartAxis").intValue,so.FindProperty("m_ConstraintCount").intValue),new[]{"m_CellSize.x","m_CellSize.y","m_Spacing.x","m_Spacing.y","m_ConstraintCount"}.Concat(Box).ToArray());
                yield return new RoundtripBinding("17e9881a7bce8124a8f855b96a8ca11a","layoutMode",p=>ReadGrid(p,true),
                    (so,f)=>WriteGrid(f,true,so.FindProperty("mArrangeType").intValue,so.FindProperty("mGridFixedType").intValue),GridFields){RelatedWrites=ItemSize};
                yield return new RoundtripBinding("dc9bc75c5f1da0246aef18a0cb88f3ca","textAutoResize",ReadLabelFit,WriteLabelFit,"m_Enabled"){ReadReference="m_textMesh"};
                yield return new RoundtripBinding("e190d043ef387ee4fad4acea6146931e","layoutMode",ReadList,WriteList,"mItemPrefabDataList.Array.data[0].mPadding"){RelatedWrites=ListGaps};
                yield return new RoundtripBinding("5f838b95f95a7a2408e315a8e5141450","layoutMode",ReadPicker,WritePicker,"m_Spacing"){ReadReference="m_ScrollRect"};
                yield return new RoundtripBinding("3245ec927659c4140ac4f8d17403cc18","layoutMode",
                    p=>new Map {["f2uFit"]=new[]{ReadFit(p)}},
                    (so,f)=>Fit(f,so.FindProperty("m_HorizontalFit").intValue,so.FindProperty("m_VerticalFit").intValue),
                    "m_HorizontalFit","m_VerticalFit"){
                    ReadMany=parts=>new Map {["f2uFit"]=parts.Select(ReadFit).ToList()}
                };
                yield return new RoundtripBinding("306cc8c2b49d7114eaa3623786fc2126","layoutPositioning",Element,
                    (_,f)=>new Map {["m_IgnoreLayout"]=f.At("layoutPositioning").Str() switch {
                        "ABSOLUTE"=>true,"AUTO"=>false,_=>throw Invalid("子项布局")
                    }},"m_IgnoreLayout"){
                    ReadMany=parts=>new Map {
                        ["layoutPositioning"]=parts.All(p=>p.At("m_IgnoreLayout").Num()==1)?"ABSOLUTE":"AUTO",
                        ["f2uElement"]=parts.Select(p=>Element(p).At("f2uElement")).ToList()
                    }
                };
                yield return new RoundtripBinding("5e2a63f914a65534585cccfd6971b2b4","horizontalConstraint",
                    Background,
                    (_,f)=>new Map {["isHorizontal"]=Stretch(f,"horizontalConstraint"),["isVertical"]=Stretch(f,"verticalConstraint")},
                    "isHorizontal","isVertical");
            }
        }
    }
}
