using System.Net;
using System.Text;
using System.Xml.Linq;

namespace AiroSharePlay.Core;

/// <summary>
/// UPnP / DLNA Digital Media Renderer (DMR 1.50) protocol helpers:
/// SSDP discovery/NOTIFY formatting, device &amp; SCPD service XMLs, SOAP control parsing, and DIDL-Lite metadata extraction.
/// </summary>
public static class DlnaRendererProtocol
{
    public const string MediaRendererDeviceType = "urn:schemas-upnp-org:device:MediaRenderer:1";
    public const string AvTransportServiceType = "urn:schemas-upnp-org:service:AVTransport:1";
    public const string RenderingControlServiceType = "urn:schemas-upnp-org:service:RenderingControl:1";
    public const string ConnectionManagerServiceType = "urn:schemas-upnp-org:service:ConnectionManager:1";

    public static readonly string[] RendererNotificationTypes =
    [
        "upnp:rootdevice",
        "__UUID__",
        MediaRendererDeviceType,
        AvTransportServiceType,
        RenderingControlServiceType,
        ConnectionManagerServiceType,
    ];

    public const string SinkProtocolInfo =
        "http-get:*:video/mp4:*," +
        "http-get:*:video/webm:*," +
        "http-get:*:video/x-matroska:*," +
        "http-get:*:video/quicktime:*," +
        "http-get:*:video/mpeg:*," +
        "http-get:*:video/x-msvideo:*," +
        "http-get:*:application/vnd.apple.mpegurl:*," +
        "http-get:*:application/x-mpegURL:*," +
        "http-get:*:image/jpeg:*," +
        "http-get:*:image/png:*," +
        "http-get:*:image/webp:*," +
        "http-get:*:image/gif:*," +
        "http-get:*:image/bmp:*," +
        "http-get:*:image/heic:*," +
        "http-get:*:audio/mpeg:*," +
        "http-get:*:audio/mp4:*," +
        "http-get:*:audio/aac:*," +
        "http-get:*:audio/wav:*," +
        "http-get:*:audio/x-wav:*," +
        "http-get:*:audio/flac:*," +
        "http-get:*:audio/ogg:*," +
        "http-get:*:audio/opus:*," +
        "http-get:*:*:*";

    public static string FormatUpnpUuid(string rawHex)
    {
        var hex = new string((rawHex ?? "").Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant().PadRight(32, '0');
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    public static IReadOnlyList<(string St, string Usn)> ResolveSsdpSearchTargets(string searchTargetHeader, string upnpUuid)
    {
        var st = (searchTargetHeader ?? "").Trim();
        var list = new List<(string St, string Usn)>();
        bool all = st.Equals("ssdp:all", StringComparison.OrdinalIgnoreCase);

        if (all || st.Equals("upnp:rootdevice", StringComparison.OrdinalIgnoreCase))
            list.Add(("upnp:rootdevice", $"uuid:{upnpUuid}::upnp:rootdevice"));
        if (all || st.Equals($"uuid:{upnpUuid}", StringComparison.OrdinalIgnoreCase))
            list.Add(($"uuid:{upnpUuid}", $"uuid:{upnpUuid}"));
        if (all || st.Contains("MediaRenderer", StringComparison.OrdinalIgnoreCase))
            list.Add((MediaRendererDeviceType, $"uuid:{upnpUuid}::{MediaRendererDeviceType}"));
        if (all || st.Contains("AVTransport", StringComparison.OrdinalIgnoreCase))
            list.Add((AvTransportServiceType, $"uuid:{upnpUuid}::{AvTransportServiceType}"));
        if (all || st.Contains("RenderingControl", StringComparison.OrdinalIgnoreCase))
            list.Add((RenderingControlServiceType, $"uuid:{upnpUuid}::{RenderingControlServiceType}"));
        if (all || st.Contains("ConnectionManager", StringComparison.OrdinalIgnoreCase))
            list.Add((ConnectionManagerServiceType, $"uuid:{upnpUuid}::{ConnectionManagerServiceType}"));

        return list;
    }

    public static string BuildDeviceDescriptionXml(string deviceName, string upnpUuid, string baseUrl) => $"""
<?xml version="1.0" encoding="utf-8"?>
<root xmlns="urn:schemas-upnp-org:device-1-0" xmlns:dlna="urn:schemas-dlna-org:device-1-0">
  <specVersion><major>1</major><minor>0</minor></specVersion>
  <URLBase>{WebUtility.HtmlEncode(baseUrl)}</URLBase>
  <device>
    <deviceType>{MediaRendererDeviceType}</deviceType>
    <friendlyName>{WebUtility.HtmlEncode(deviceName)}</friendlyName>
    <manufacturer>AiroNotch</manufacturer>
    <manufacturerURL>https://github.com/asepsayyad007/AiroNotch</manufacturerURL>
    <modelDescription>AiroNotch DLNA Media Renderer</modelDescription>
    <modelName>AiroNotch Cast</modelName>
    <modelNumber>1.0</modelNumber>
    <serialNumber>{WebUtility.HtmlEncode(upnpUuid)}</serialNumber>
    <UDN>uuid:{WebUtility.HtmlEncode(upnpUuid)}</UDN>
    <dlna:X_DLNADOC>DMR-1.50</dlna:X_DLNADOC>
    <iconList>
      <icon>
        <mimetype>image/png</mimetype>
        <width>64</width>
        <height>64</height>
        <depth>24</depth>
        <url>/setup/icon.png</url>
      </icon>
    </iconList>
    <serviceList>
      <service>
        <serviceType>{AvTransportServiceType}</serviceType>
        <serviceId>urn:upnp-org:serviceId:AVTransport</serviceId>
        <SCPDURL>/dlna/avtransport.xml</SCPDURL>
        <controlURL>/dlna/control/avtransport</controlURL>
        <eventSubURL>/dlna/event/avtransport</eventSubURL>
      </service>
      <service>
        <serviceType>{RenderingControlServiceType}</serviceType>
        <serviceId>urn:upnp-org:serviceId:RenderingControl</serviceId>
        <SCPDURL>/dlna/renderingcontrol.xml</SCPDURL>
        <controlURL>/dlna/control/renderingcontrol</controlURL>
        <eventSubURL>/dlna/event/renderingcontrol</eventSubURL>
      </service>
      <service>
        <serviceType>{ConnectionManagerServiceType}</serviceType>
        <serviceId>urn:upnp-org:serviceId:ConnectionManager</serviceId>
        <SCPDURL>/dlna/connectionmanager.xml</SCPDURL>
        <controlURL>/dlna/control/connectionmanager</controlURL>
        <eventSubURL>/dlna/event/connectionmanager</eventSubURL>
      </service>
    </serviceList>
  </device>
</root>
""";

    public const string AvTransportScpdXml = """
<?xml version="1.0" encoding="utf-8"?>
<scpd xmlns="urn:schemas-upnp-org:service-1-0">
  <specVersion><major>1</major><minor>0</minor></specVersion>
  <actionList>
    <action><name>SetAVTransportURI</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>CurrentURI</name><direction>in</direction><relatedStateVariable>AVTransportURI</relatedStateVariable></argument>
      <argument><name>CurrentURIMetaData</name><direction>in</direction><relatedStateVariable>AVTransportURIMetaData</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>SetNextAVTransportURI</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>NextURI</name><direction>in</direction><relatedStateVariable>NextAVTransportURI</relatedStateVariable></argument>
      <argument><name>NextURIMetaData</name><direction>in</direction><relatedStateVariable>NextAVTransportURIMetaData</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>Play</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Speed</name><direction>in</direction><relatedStateVariable>TransportPlaySpeed</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>Pause</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>Stop</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>Seek</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Unit</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_SeekMode</relatedStateVariable></argument>
      <argument><name>Target</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_SeekTarget</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetTransportInfo</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>CurrentTransportState</name><direction>out</direction><relatedStateVariable>TransportState</relatedStateVariable></argument>
      <argument><name>CurrentTransportStatus</name><direction>out</direction><relatedStateVariable>TransportStatus</relatedStateVariable></argument>
      <argument><name>CurrentSpeed</name><direction>out</direction><relatedStateVariable>TransportPlaySpeed</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetPositionInfo</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Track</name><direction>out</direction><relatedStateVariable>CurrentTrack</relatedStateVariable></argument>
      <argument><name>TrackDuration</name><direction>out</direction><relatedStateVariable>CurrentTrackDuration</relatedStateVariable></argument>
      <argument><name>TrackMetaData</name><direction>out</direction><relatedStateVariable>CurrentTrackMetaData</relatedStateVariable></argument>
      <argument><name>TrackURI</name><direction>out</direction><relatedStateVariable>CurrentTrackURI</relatedStateVariable></argument>
      <argument><name>RelTime</name><direction>out</direction><relatedStateVariable>RelativeTimePosition</relatedStateVariable></argument>
      <argument><name>AbsTime</name><direction>out</direction><relatedStateVariable>AbsoluteTimePosition</relatedStateVariable></argument>
      <argument><name>RelCount</name><direction>out</direction><relatedStateVariable>RelativeCounterPosition</relatedStateVariable></argument>
      <argument><name>AbsCount</name><direction>out</direction><relatedStateVariable>AbsoluteCounterPosition</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetMediaInfo</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>NrTracks</name><direction>out</direction><relatedStateVariable>NumberOfTracks</relatedStateVariable></argument>
      <argument><name>MediaDuration</name><direction>out</direction><relatedStateVariable>CurrentMediaDuration</relatedStateVariable></argument>
      <argument><name>CurrentURI</name><direction>out</direction><relatedStateVariable>AVTransportURI</relatedStateVariable></argument>
      <argument><name>CurrentURIMetaData</name><direction>out</direction><relatedStateVariable>AVTransportURIMetaData</relatedStateVariable></argument>
      <argument><name>NextURI</name><direction>out</direction><relatedStateVariable>NextAVTransportURI</relatedStateVariable></argument>
      <argument><name>NextURIMetaData</name><direction>out</direction><relatedStateVariable>NextAVTransportURIMetaData</relatedStateVariable></argument>
      <argument><name>PlayMedium</name><direction>out</direction><relatedStateVariable>PlaybackStorageMedium</relatedStateVariable></argument>
      <argument><name>RecordMedium</name><direction>out</direction><relatedStateVariable>RecordStorageMedium</relatedStateVariable></argument>
      <argument><name>WriteStatus</name><direction>out</direction><relatedStateVariable>RecordMediumWriteStatus</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetDeviceCapabilities</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>PlayMedia</name><direction>out</direction><relatedStateVariable>PossiblePlaybackStorageMedia</relatedStateVariable></argument>
      <argument><name>RecMedia</name><direction>out</direction><relatedStateVariable>PossibleRecordStorageMedia</relatedStateVariable></argument>
      <argument><name>RecQualityModes</name><direction>out</direction><relatedStateVariable>PossibleRecordQualityModes</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetCurrentTransportActions</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Actions</name><direction>out</direction><relatedStateVariable>CurrentTransportActions</relatedStateVariable></argument>
    </argumentList></action>
  </actionList>
  <serviceStateTable>
    <stateVariable sendEvents="yes"><name>LastChange</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>TransportState</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>TransportStatus</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>TransportPlaySpeed</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>NumberOfTracks</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>CurrentTrack</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>CurrentTrackDuration</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>CurrentMediaDuration</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>CurrentTrackMetaData</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>CurrentTrackURI</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>AVTransportURI</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>AVTransportURIMetaData</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>NextAVTransportURI</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>NextAVTransportURIMetaData</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>PlaybackStorageMedium</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>RecordStorageMedium</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>RecordMediumWriteStatus</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>PossiblePlaybackStorageMedia</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>PossibleRecordStorageMedia</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>PossibleRecordQualityModes</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>CurrentTransportActions</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>RelativeTimePosition</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>AbsoluteTimePosition</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>RelativeCounterPosition</name><dataType>i4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>AbsoluteCounterPosition</name><dataType>i4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_InstanceID</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_SeekMode</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_SeekTarget</name><dataType>string</dataType></stateVariable>
  </serviceStateTable>
</scpd>
""";

    public const string RenderingControlScpdXml = """
<?xml version="1.0" encoding="utf-8"?>
<scpd xmlns="urn:schemas-upnp-org:service-1-0">
  <specVersion><major>1</major><minor>0</minor></specVersion>
  <actionList>
    <action><name>GetVolume</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
      <argument><name>CurrentVolume</name><direction>out</direction><relatedStateVariable>Volume</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>SetVolume</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
      <argument><name>DesiredVolume</name><direction>in</direction><relatedStateVariable>Volume</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetMute</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
      <argument><name>CurrentMute</name><direction>out</direction><relatedStateVariable>Mute</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>SetMute</name><argumentList>
      <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
      <argument><name>DesiredMute</name><direction>in</direction><relatedStateVariable>Mute</relatedStateVariable></argument>
    </argumentList></action>
  </actionList>
  <serviceStateTable>
    <stateVariable sendEvents="yes"><name>LastChange</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>Volume</name><dataType>ui2</dataType><allowedValueRange><minimum>0</minimum><maximum>100</maximum><step>1</step></allowedValueRange></stateVariable>
    <stateVariable sendEvents="no"><name>Mute</name><dataType>boolean</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_InstanceID</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_Channel</name><dataType>string</dataType></stateVariable>
  </serviceStateTable>
</scpd>
""";

    public const string ConnectionManagerScpdXml = """
<?xml version="1.0" encoding="utf-8"?>
<scpd xmlns="urn:schemas-upnp-org:service-1-0">
  <specVersion><major>1</major><minor>0</minor></specVersion>
  <actionList>
    <action><name>GetProtocolInfo</name><argumentList>
      <argument><name>Source</name><direction>out</direction><relatedStateVariable>SourceProtocolInfo</relatedStateVariable></argument>
      <argument><name>Sink</name><direction>out</direction><relatedStateVariable>SinkProtocolInfo</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetCurrentConnectionIDs</name><argumentList>
      <argument><name>ConnectionIDs</name><direction>out</direction><relatedStateVariable>CurrentConnectionIDs</relatedStateVariable></argument>
    </argumentList></action>
    <action><name>GetCurrentConnectionInfo</name><argumentList>
      <argument><name>ConnectionID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_ConnectionID</relatedStateVariable></argument>
      <argument><name>RcsID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_RcsID</relatedStateVariable></argument>
      <argument><name>AVTransportID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_AVTransportID</relatedStateVariable></argument>
      <argument><name>ProtocolInfo</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ProtocolInfo</relatedStateVariable></argument>
      <argument><name>PeerConnectionManager</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ConnectionManager</relatedStateVariable></argument>
      <argument><name>PeerConnectionID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ConnectionID</relatedStateVariable></argument>
      <argument><name>Direction</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_Direction</relatedStateVariable></argument>
      <argument><name>Status</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ConnectionStatus</relatedStateVariable></argument>
    </argumentList></action>
  </actionList>
  <serviceStateTable>
    <stateVariable sendEvents="yes"><name>SourceProtocolInfo</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="yes"><name>SinkProtocolInfo</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="yes"><name>CurrentConnectionIDs</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_ConnectionStatus</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_ConnectionManager</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_Direction</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_ProtocolInfo</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_ConnectionID</name><dataType>i4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_AVTransportID</name><dataType>i4</dataType></stateVariable>
    <stateVariable sendEvents="no"><name>A_ARG_TYPE_RcsID</name><dataType>i4</dataType></stateVariable>
  </serviceStateTable>
</scpd>
""";

    public static (string Action, Dictionary<string, string> Args) ParseSoapRequest(string? soapActionHeader, string xmlBody)
    {
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string action = "";

        if (!string.IsNullOrWhiteSpace(soapActionHeader))
        {
            var cleaned = soapActionHeader.Trim().Trim('"');
            int hash = cleaned.IndexOf('#');
            if (hash >= 0 && hash + 1 < cleaned.Length)
                action = cleaned[(hash + 1)..].Trim();
        }

        if (!string.IsNullOrWhiteSpace(xmlBody))
        {
            try
            {
                var doc = XDocument.Parse(xmlBody);
                var bodyEl = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Body", StringComparison.OrdinalIgnoreCase));
                var actionEl = bodyEl?.Elements().FirstOrDefault();
                if (actionEl is not null)
                {
                    if (string.IsNullOrEmpty(action))
                        action = actionEl.Name.LocalName;
                    foreach (var child in actionEl.Elements())
                        args[child.Name.LocalName] = child.Value ?? "";
                }
            }
            catch { }
        }

        return (action, args);
    }

    public static string BuildSoapResponse(string serviceType, string action, params (string Key, string Value)[] outputs)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="utf-8"?>""");
        sb.Append("""<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">""");
        sb.Append("<s:Body>");
        sb.Append($"<u:{WebUtility.HtmlEncode(action)}Response xmlns:u=\"{WebUtility.HtmlEncode(serviceType)}\">");
        foreach (var (k, v) in outputs)
            sb.Append($"<{k}>{WebUtility.HtmlEncode(v)}</{k}>");
        sb.Append($"</u:{WebUtility.HtmlEncode(action)}Response>");
        sb.Append("</s:Body></s:Envelope>");
        return sb.ToString();
    }

    public static string BuildSoapFault(int errorCode, string description) => $"""
<?xml version="1.0" encoding="utf-8"?>
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
  <s:Body>
    <s:Fault>
      <faultcode>s:Client</faultcode>
      <faultstring>UPnPError</faultstring>
      <detail>
        <UPnPError xmlns="urn:schemas-upnp-org:control-1-0">
          <errorCode>{errorCode}</errorCode>
          <errorDescription>{WebUtility.HtmlEncode(description)}</errorDescription>
        </UPnPError>
      </detail>
    </s:Fault>
  </s:Body>
</s:Envelope>
""";

    public static (string Title, string ContentType, double DurationSec) ParseDidlMetadata(string? didlXml)
    {
        if (string.IsNullOrWhiteSpace(didlXml))
            return ("", "", 0);
        try
        {
            var trimmed = didlXml.Trim();
            if (trimmed.StartsWith("&lt;", StringComparison.Ordinal))
                trimmed = WebUtility.HtmlDecode(trimmed);
            var doc = XDocument.Parse(trimmed);
            var item = doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase));
            if (item is null) return ("", "", 0);

            var title = item.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
            var upnpClass = item.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("class", StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
            var res = item.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("res", StringComparison.OrdinalIgnoreCase));

            string mime = "";
            double durationSec = 0;
            if (res is not null)
            {
                var proto = res.Attribute("protocolInfo")?.Value ?? "";
                var parts = proto.Split(':');
                if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]) && parts[2] != "*")
                    mime = parts[2].Split(';')[0].Trim();
                durationSec = ParseDlnaTimeSeconds(res.Attribute("duration")?.Value);
            }

            if (string.IsNullOrWhiteSpace(mime) || mime.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                if (upnpClass.Contains("imageItem", StringComparison.OrdinalIgnoreCase)) mime = "image/jpeg";
                else if (upnpClass.Contains("audioItem", StringComparison.OrdinalIgnoreCase)) mime = "audio/mpeg";
                else if (upnpClass.Contains("videoItem", StringComparison.OrdinalIgnoreCase)) mime = "video/mp4";
            }

            return (title, mime, durationSec);
        }
        catch
        {
            return ("", "", 0);
        }
    }

    public static double ParseDlnaTimeSeconds(string? ts)
    {
        if (string.IsNullOrWhiteSpace(ts)) return 0;
        var clean = ts.Trim();
        int dot = clean.IndexOf('.');
        double frac = 0;
        if (dot >= 0)
        {
            if (double.TryParse("0" + clean[dot..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
                frac = f;
            clean = clean[..dot];
        }
        var parts = clean.Split(':');
        if (parts.Length == 3 &&
            int.TryParse(parts[0], out int h) &&
            int.TryParse(parts[1], out int m) &&
            int.TryParse(parts[2], out int s))
        {
            return Math.Max(0, h * 3600 + m * 60 + s + frac);
        }
        if (parts.Length == 2 &&
            int.TryParse(parts[0], out int m2) &&
            int.TryParse(parts[1], out int s2))
        {
            return Math.Max(0, m2 * 60 + s2 + frac);
        }
        if (double.TryParse(clean, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double raw))
            return Math.Max(0, raw + frac);
        return 0;
    }

    public static string FormatDlnaTime(double totalSeconds)
    {
        if (totalSeconds <= 0 || double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds))
            return "00:00:00";
        var whole = (long)Math.Floor(totalSeconds);
        long h = whole / 3600;
        long m = (whole % 3600) / 60;
        long s = whole % 60;
        return $"{h:00}:{m:00}:{s:00}";
    }

    public static string FormatDlnaSenderLabel(string? userAgent, string remoteIp)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return $"DLNA ({remoteIp})";
        if (userAgent.Contains("BubbleUPnP", StringComparison.OrdinalIgnoreCase)) return "BubbleUPnP";
        if (userAgent.Contains("VLC", StringComparison.OrdinalIgnoreCase) || userAgent.Contains("libvlc", StringComparison.OrdinalIgnoreCase)) return "VLC Cast";
        if (userAgent.Contains("Xiaomi", StringComparison.OrdinalIgnoreCase) || userAgent.Contains("MIUI", StringComparison.OrdinalIgnoreCase)) return "Xiaomi DLNA";
        if (userAgent.Contains("Kodi", StringComparison.OrdinalIgnoreCase)) return "Kodi DLNA";
        if (userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase) || userAgent.Contains("Dalvik", StringComparison.OrdinalIgnoreCase)) return $"Android DLNA ({remoteIp})";
        return $"DLNA ({remoteIp})";
    }
}
