using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    // Author-supplied exact semantic keys. Natural language interpretation belongs to the caller.
    internal static class BobControls
    {
        internal static JArray Discover(JObject definitions,string target)
        {
            bool Matches(string candidate)=>string.Equals(candidate,target,StringComparison.OrdinalIgnoreCase);
            var result=new JArray();
            foreach (var p in definitions.Properties())
            {
                var def=(JObject)p.Value;
                Fields(def,"min","max","default","objects","step","description","tags","unit");
                if (def["unit"]!=null && (string)def["unit"] is not ("m" or "deg" or "ratio"))
                    throw new ArgumentException("Unknown control unit.");
                var labels=((JArray)def["objects"]).Values<string>().ToArray();
                var tags=((JArray)def["tags"]??new JArray()).Values<string>();
                if (target==null || Matches(p.Name) || tags.Any(Matches) ||
                    labels.Any(k=>Matches(k) || Matches(BobGeometry.Part(k)))) result.Add(p.Name);
            }
            if (target!=null && result.Count==0) throw new ArgumentException("No exposed control matches: "+target);
            return result;
        }

        internal static JObject Edit(JObject definitions,JObject request,JObject previous,JArray keys)
        {
            if (request["change"]==null) return (JObject)request["values"]??new JObject();
            if (request["target"]==null || request["values"]!=null || keys.Count!=1 || previous==null)
                throw new ArgumentException("Select one current control using discover. Candidates: "+keys);
            var change=(JObject)request["change"];
            Fields(change,"amount","unit");
            string key=(string)keys[0];
            var def=definitions[key];
            float start=Number(previous["values"][key],-100000,100000);
            float delta=Number(change["amount"],-100000,100000);
            string unit=(string)def["unit"];
            float result=(string)change["unit"] switch
            {
                "%" when start!=0=>start*(1+delta/100),
                "cm" when unit=="m"=>start+delta/100,
                "mm" when unit=="m"=>start+delta/1000,
                var supplied when unit!=null && supplied==unit=>start+delta,
                _=>throw new ArgumentException("Incompatible delta unit or zero relative baseline.")
            };
            return new JObject { [key]=result };
        }
    }
}
