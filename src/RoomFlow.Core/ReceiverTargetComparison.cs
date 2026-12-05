using System.Collections.Immutable;
using System.Globalization;
namespace RoomFlow.Core;

public enum ReceiverTargetProperty { Unknown,DeviceIdentity,Model,AlternateModel,Features,LegacyFeatures,StatusFlags,LegacyStatusFlags,PasswordRequired,AccessControl,AccessType,ServiceInventory }
public enum ReceiverAdvertisementScope { Aggregate,AirPlayService,RaopService,OtherService }
public enum ReceiverPropertyValueClass { Missing,Opaque,UnsignedNumber,Boolean,Invalid,Multiple }
public sealed record ReceiverPropertyDifference(int LogicalOrdinal,int MemberOrdinal,int ServiceOrdinal,ReceiverAdvertisementScope Scope,ReceiverTargetProperty Property,ReceiverPropertyValueClass BeforeClass,ReceiverPropertyValueClass AfterClass,bool RepresentationOnly,uint? BeforeStatus=null,uint? AfterStatus=null,uint? StatusXor=null,ulong? FeatureXor=null);
public sealed record ReceiverTargetComparison(ImmutableArray<ReceiverPropertyDifference> Changes,int TotalChanges)
{
    public const int MaximumChanges=32;
    private static readonly (string Key,ReceiverTargetProperty Property)[] Fields =
    [ ("deviceid",ReceiverTargetProperty.DeviceIdentity),("model",ReceiverTargetProperty.Model),("am",ReceiverTargetProperty.AlternateModel),("features",ReceiverTargetProperty.Features),("ft",ReceiverTargetProperty.LegacyFeatures),("sf",ReceiverTargetProperty.StatusFlags),("flags",ReceiverTargetProperty.LegacyStatusFlags),("pw",ReceiverTargetProperty.PasswordRequired),("acl",ReceiverTargetProperty.AccessControl),("act",ReceiverTargetProperty.AccessType) ];

    // Called only after the unchanged guard rejected a snapshot. No raw string
    // enters this record. Ordinals follow the original selected request/member
    // order; service ordinals follow that member's original service inventory.
    public static ReceiverTargetComparison Capture(ImmutableArray<ResolvedReceiver> before,ImmutableArray<ResolvedReceiver> after)
    {
        var changes=ImmutableArray.CreateBuilder<ReceiverPropertyDifference>();int total=0;
        void Add(ReceiverPropertyDifference value){if(total<int.MaxValue)total++;if(changes.Count<MaximumChanges)changes.Add(value);}
        for(int logical=0;logical<before.Length;logical++)
        {
            if(logical>=after.Length || before[logical].Logical.Id!=after[logical].Logical.Id)continue;
            for(int member=0;member<before[logical].Members.Length;member++)
            {
                var old=before[logical].Members[member];var current=after[logical].Members.FirstOrDefault(item=>item.Id==old.Id);if(current is null)continue;
                void Compare(IReadOnlyDictionary<string,string> a,IReadOnlyDictionary<string,string> b,ReceiverAdvertisementScope scope,int service)
                {
                    foreach(var (key,property) in Fields)
                    {
                        var x=a.Where(pair=>pair.Key.Equals(key,StringComparison.OrdinalIgnoreCase)).OrderBy(pair=>pair.Key,StringComparer.Ordinal).ToArray();
                        var y=b.Where(pair=>pair.Key.Equals(key,StringComparison.OrdinalIgnoreCase)).OrderBy(pair=>pair.Key,StringComparer.Ordinal).ToArray();
                        var normalizedX=x.Select(pair=>new KeyValuePair<string,string>(pair.Key,ReceiverStatusFlags.ComparisonValue(pair.Key,pair.Value)));
                        var normalizedY=y.Select(pair=>new KeyValuePair<string,string>(pair.Key,ReceiverStatusFlags.ComparisonValue(pair.Key,pair.Value)));
                        // Ignore exactly the same activity-only changes as the
                        // guard. They must never be presented as failure causes.
                        if(normalizedX.SequenceEqual(normalizedY))continue;
                        string? xv=x.Length==1?x[0].Value:null,yv=y.Length==1?y[0].Value:null;
                        ReceiverPropertyValueClass xc=ValueClass(property,x),yc=ValueClass(property,y);bool representation=xv is not null&&yv is not null&&xv==yv;
                        uint? xs=null,ys=null,sxor=null;ulong? fxor=null;
                        if(property is ReceiverTargetProperty.StatusFlags or ReceiverTargetProperty.LegacyStatusFlags)
                        {
                            if(xv is not null&&ReceiverStatusFlags.TryParse(xv,out uint bits))xs=bits;
                            if(yv is not null&&ReceiverStatusFlags.TryParse(yv,out bits))ys=bits;
                            if(xs.HasValue&&ys.HasValue){sxor=xs.Value^ys.Value;representation=ReceiverStatusFlags.PreparationValue(xs.Value)==ReceiverStatusFlags.PreparationValue(ys.Value);}
                        }
                        else if(property is ReceiverTargetProperty.Features or ReceiverTargetProperty.LegacyFeatures)
                        {if(TryFeatures(xv,out ulong xb)&&TryFeatures(yv,out ulong yb)){fxor=xb^yb;representation=xb==yb;}}
                        else if(property==ReceiverTargetProperty.PasswordRequired&&x.Length<=1&&y.Length<=1&&bool.TryParse(xv??"false",out bool xp)&&bool.TryParse(yv??"false",out bool yp))representation=xp==yp;
                        else if(property is ReceiverTargetProperty.AccessControl or ReceiverTargetProperty.AccessType && x.Length<=1&&y.Length<=1&&byte.TryParse(xv??"0",NumberStyles.None,CultureInfo.InvariantCulture,out byte xa)&&byte.TryParse(yv??"0",NumberStyles.None,CultureInfo.InvariantCulture,out byte ya))representation=xa==ya;
                        Add(new(logical+1,member+1,service,scope,property,xc,yc,representation,xs,ys,sxor,fxor));
                    }
                }
                Compare(old.AdvertisedCapabilities,current.AdvertisedCapabilities,ReceiverAdvertisementScope.Aggregate,0);
                var previous=old.Services.ToLookup(Identity);var next=current.Services.ToLookup(Identity);bool inventoryChanged=false;
                for(int service=0;service<old.Services.Length;service++)
                {
                    var advertisement=old.Services[service];var identity=Identity(advertisement);
                    if(previous[identity].Count()!=1 || next[identity].Count()!=1){inventoryChanged=true;continue;}
                    Compare(advertisement.Txt,next[identity].Single().Txt,Scope(advertisement.ServiceType),service+1);
                }
                if(inventoryChanged || next.Any(group=>!previous.Contains(group.Key)))Add(new(logical+1,member+1,0,ReceiverAdvertisementScope.Aggregate,ReceiverTargetProperty.ServiceInventory,old.Services.IsEmpty?ReceiverPropertyValueClass.Missing:ReceiverPropertyValueClass.Opaque,current.Services.IsEmpty?ReceiverPropertyValueClass.Missing:ReceiverPropertyValueClass.Opaque,false));
            }
        }
        return new(changes.ToImmutable(),total);
    }
    private static (string Type,string Host,ushort Port,int Interface) Identity(ServiceAdvertisement service)=>(service.ServiceType,service.Host,service.Port,service.InterfaceIndex);
    private static ReceiverAdvertisementScope Scope(string type)=>type.Equals("_airplay._tcp.local.",StringComparison.OrdinalIgnoreCase)?ReceiverAdvertisementScope.AirPlayService:type.Equals("_raop._tcp.local.",StringComparison.OrdinalIgnoreCase)?ReceiverAdvertisementScope.RaopService:ReceiverAdvertisementScope.OtherService;
    private static ReceiverPropertyValueClass ValueClass(ReceiverTargetProperty property,KeyValuePair<string,string>[] values)
    {
        if(values.Length==0)return ReceiverPropertyValueClass.Missing;if(values.Length!=1)return ReceiverPropertyValueClass.Multiple;string value=values[0].Value;
        return property switch
        {
            ReceiverTargetProperty.StatusFlags or ReceiverTargetProperty.LegacyStatusFlags=>ReceiverStatusFlags.TryParse(value,out _)?ReceiverPropertyValueClass.UnsignedNumber:ReceiverPropertyValueClass.Invalid,
            ReceiverTargetProperty.Features or ReceiverTargetProperty.LegacyFeatures=>TryFeatures(value,out _)?ReceiverPropertyValueClass.UnsignedNumber:ReceiverPropertyValueClass.Invalid,
            ReceiverTargetProperty.PasswordRequired=>bool.TryParse(value,out _)?ReceiverPropertyValueClass.Boolean:ReceiverPropertyValueClass.Invalid,
            ReceiverTargetProperty.AccessControl or ReceiverTargetProperty.AccessType=>byte.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)?ReceiverPropertyValueClass.UnsignedNumber:ReceiverPropertyValueClass.Invalid,
            _=>ReceiverPropertyValueClass.Opaque
        };
    }
    // Diagnostic decoder only; never used to grant a capability or access mode.
    private static bool TryFeatures(string? value,out ulong bits)
    {
        bits=0;if(value is null||value.Length>40)return false;var words=value.Split(',');if(words.Length is <1 or >2)return false;
        bool Word(string text,out uint number){text=text.Trim();if(text.StartsWith("0x",StringComparison.OrdinalIgnoreCase))text=text[2..];return uint.TryParse(text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out number);}
        if(!Word(words[0],out uint low))return false;if(words.Length==1){bits=low;return true;}if(!Word(words[1],out uint high))return false;bits=((ulong)high<<32)|low;return true;
    }
}
