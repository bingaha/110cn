using System.Globalization;
using System.Net;

namespace Serve100.Protocol;

/// <summary>AF044 N1/033F47B0, for the existing local body-codec compatibility entry only.</summary>
public static class LocalChannelInformationPackets
{
    public const ushort Opcode=1;
    public const int CodecMaterialLength=334;
    public const ulong Client100CmdPacketCount=1931,Client100NotiPacketCount=2120;
    public const ulong Client110CmdPacketCount=2236,Client110NotiPacketCount=2574;

    public static byte[] Create(ushort channelId,long unixSeconds,ReadOnlySpan<byte> codecMaterial,string? displayName=null,
        IReadOnlyList<string>? identifyAddresses=null,ushort identifyPrimaryPort=0,ushort identifySecondaryPort=0,byte serverGroup=0,
        bool client110=false)
    {
        if(channelId is 0 or >255||unixSeconds is <=0 or >int.MaxValue||codecMaterial.Length!=CodecMaterialLength)
            throw new ProtocolException("Invalid initial channel information");
        if(identifyAddresses is null)
        {
            if(identifyPrimaryPort!=0||identifySecondaryPort!=0)
                throw new ProtocolException("NAT identify ports require advertised IPv4 addresses");
        }
        else if(identifyAddresses.Count is <1 or >4||identifyPrimaryPort==0||identifySecondaryPort==0||identifyPrimaryPort==identifySecondaryPort)
            throw new ProtocolException("NAT identify requires bounded addresses and two distinct listening ports");
        var protobuf=new PacketWriter(512);
        Number(protobuf,2,1);
        Bytes(protobuf,3,codecMaterial);
        Bytes(protobuf,4,ChannelNameEncoding.Encode(displayName??"ch."+channelId.ToString(CultureInfo.InvariantCulture)));
        // Unassigned fields retain the native protobuf constructor defaults.
        // In particular field5 starts at zero; it is not an account identity.
        Number(protobuf,7,serverGroup); // Published server group, distinct from channel ID.
        Number(protobuf,8,channelId);
        Number(protobuf,9,0); // Ordinary controller; native table has four entries.
        Number(protobuf,11,(ulong)unixSeconds);
        // Native serializer0015BB0A/0015BB3E/0015BB5D and consumer
        // 033F4EE9/033F5205: identify hosts, primary and secondary UDP ports.
        if(identifyAddresses is not null)
        {
            var addresses=new HashSet<string>(StringComparer.Ordinal);
            foreach(string address in identifyAddresses)
            {
                if(!IPAddress.TryParse(address,out var parsed)||parsed.GetAddressBytes().Length!=4||
                    parsed.ToString()!=address||parsed.Equals(IPAddress.Any)||!addresses.Add(address))
                    throw new ProtocolException("NAT identify addresses must be distinct numeric IPv4 addresses");
                Bytes(protobuf,12,System.Text.Encoding.ASCII.GetBytes(address));
            }
            Number(protobuf,13,identifyPrimaryPort);Number(protobuf,14,identifySecondaryPort);
        }
        // Empty UDP lists/zero ports retain the native 0.0.0.0 fallback.
        // This is the CRC XOR switch, not a body codec or protection switch.
        Number(protobuf,30002,0);
        Number(protobuf,30004,client110?Client110CmdPacketCount:Client100CmdPacketCount);
        Number(protobuf,30005,client110?Client110NotiPacketCount:Client100NotiPacketCount);
        return new PacketWriter(516).Block(protobuf.Bytes()).Bytes();
    }

    private static void Number(PacketWriter writer,uint field,ulong value)
    {Varint(writer,(ulong)field<<3);Varint(writer,value);}
    private static void Bytes(PacketWriter writer,uint field,ReadOnlySpan<byte> value)
    {Varint(writer,((ulong)field<<3)|2);Varint(writer,(ulong)value.Length);writer.Raw(value);}
    private static void Varint(PacketWriter writer,ulong value)
    {
        while(value>=128){writer.U8((byte)((value&127)|128));value>>=7;}
        writer.U8((byte)value);
    }
}
