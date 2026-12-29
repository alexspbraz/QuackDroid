using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.PortableDevices;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace QuackDroid;

/// <summary>One object on an MTP device. Modified is the device's local time.</summary>
record MtpItem(string Id, string Name, bool IsDir, long Size, DateTime Modified);

/// <param name="Id">The path Windows Portable Devices knows it by.</param>
/// <param name="UsbSerial">Null when Windows made the id up.</param>
record MtpDevice(string Id, string Name, string UsbSerial);

/// <summary>The raw calls. Not thread safe: one call at a time. Failures are IOException.</summary>
interface IMtpStore : IDisposable
{
    const string Root = "DEVICE";
    /// <summary>Throws on any error: never a partial list.</summary>
    List<MtpItem> Children(string id);
    /// <returns>null when it is gone.</returns>
    MtpItem Item(string id);
    string CreateFolder(string parent, string name);
    /// <summary>Takes back what it wrote when it fails or is cancelled. An existing name is refused.</summary>
    string Upload(string parent, string name, Stream data, long size, DateTime modified, Action<long> sent, CancellationToken ct);
    void Download(string id, Stream to, Action<long> received, CancellationToken ct);
    /// <summary>Throws unless the name really changed.</summary>
    void Rename(string id, string name);
    void Delete(string id, bool recursive);
    (long Total, long Free, bool Fixed) Space(string storageId);
}

static unsafe class Mtp
{
    public static string UsbSerial(string instanceId, string parentId)
    {
        // A function of a composite device (&MI_) carries no serial; its parent does.
        var id = instanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase) ? parentId : instanceId;
        var last = id?[(id.LastIndexOf('\\') + 1)..];
        return last is { Length: > 0 } && !last.Contains('&') ? last : null;
    }

    /// <summary>Phones and cameras on USB. Memory sticks are listed by Windows too, but not as "usb#".</summary>
    public static List<MtpDevice> Devices()
    {
#if DEBUG
        if (Fake != null) return Fake.Value.Devices;
        if (Adb.Fake != null) return []; // a demo shows no real phone
#endif
        IPortableDeviceManager manager = null;
        try
        {
            // Inside the try: a Windows without the media features has no such class.
            manager = (IPortableDeviceManager)new PortableDeviceManager();
            manager.RefreshDeviceList();
            uint count = 0;
            manager.GetDevices(null, ref count);
            var ids = new PWSTR[count];
            if (count > 0) fixed (PWSTR* p = ids) manager.GetDevices(p, ref count);
            List<MtpDevice> found = [];
            foreach (var raw in ids.Take((int)count))
            {
                var id = raw.ToString();
                Marshal.FreeCoTaskMem((nint)raw.Value);
                if (!id.StartsWith(@"\\?\usb#", StringComparison.OrdinalIgnoreCase)) continue;
                var instance = id[4..id.LastIndexOf('#')].Replace('#', '\\').ToUpperInvariant();
                found.Add(new(id, FriendlyName(manager, id), UsbSerial(instance, Parent(instance))));
            }
            return found;
        }
        catch (Exception ex) { throw new IOException(ex.Message, ex); }
        finally { if (manager != null) Marshal.FinalReleaseComObject(manager); }
    }

    static string FriendlyName(IPortableDeviceManager manager, string id)
    {
        try
        {
            var name = new char[260];
            uint length = (uint)name.Length;
            fixed (char* i = id)
            fixed (char* n = name) manager.GetDeviceFriendlyName(i, n, ref length);
            return new string(name).TrimEnd('\0');
        }
        catch (COMException) { return ""; }
    }

    static string Parent(string instance)
    {
        fixed (char* i = instance)
        {
            if (PInvoke.CM_Locate_DevNode(out var node, i, 0) != CONFIGRET.CR_SUCCESS || PInvoke.CM_Get_Parent(out var parent, node, 0) != CONFIGRET.CR_SUCCESS) return null;
            var id = stackalloc char[512];
            return PInvoke.CM_Get_Device_IDW(parent, id, 512, 0) == CONFIGRET.CR_SUCCESS ? new string(id) : null;
        }
    }

    /// <summary>With adb running, a phone is only taken over MTP once adb has not had it for a few seconds:
    /// adb finds it a moment later, or loses it for a moment, and the screen must not jump between the two.</summary>
    /// <param name="since">For each MTP id, when it was first seen or adb last had it.</param>
    public static List<MtpDevice> Settled(List<MtpDevice> found, List<Device> adb, bool adbRunning, Dictionary<string, DateTime> since, DateTime now)
    {
        foreach (var gone in since.Keys.Except(found.Select(d => d.Id)).ToList()) since.Remove(gone);
        return [.. found.Where(device =>
        {
            var there = adb.Find(d => string.Equals(d.Serial, device.UsbSerial, StringComparison.OrdinalIgnoreCase));
            if (!since.ContainsKey(device.Id) || there is { Ready: true }) since[device.Id] = now;
            // Ready is left to Merge; "unauthorized" will not become ready by waiting.
            return !adbRunning || there is { Ready: true } or { State: "unauthorized" } || now - since[device.Id] >= TimeSpan.FromSeconds(5);
        })];
    }

    static string Usb(Device d) => d == null ? null : d.Mtp ? d.UsbSerial : d.Wireless ? null : d.Serial;

    /// <summary>One phone on the cable, reached by adb in one and by MTP in the other.</summary>
    public static bool SamePhone(Device a, Device b) => Usb(a) is { } serial && string.Equals(serial, Usb(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>One list for both ways in, each device once: adb when it works, else MTP.</summary>
    /// <param name="adbSerialNumbers">The serial numbers of the devices adb reaches over the network.</param>
    public static List<Device> Merge(List<Device> adb, List<MtpDevice> mtp, IReadOnlyCollection<string> adbSerialNumbers)
    {
        List<Device> found = [.. adb];
        foreach (var device in mtp)
        {
            bool Same(string serial) => string.Equals(serial, device.UsbSerial, StringComparison.OrdinalIgnoreCase);
            if (device.UsbSerial != null && (adb.Any(d => d.Ready && Same(d.Serial)) || adbSerialNumbers.Any(Same))) continue;
            var waiting = found.Find(d => Same(d.Serial));
            if (waiting != null) found.Remove(waiting);
            found.Add(new("mtp:" + device.Id, "device", device.Name, UsbSerial: device.UsbSerial, NotAllowed: waiting?.State == "unauthorized"));
        }
        return Adb.Twins(found);
    }

#if DEBUG
    /// <summary>For demo mode: invented devices and the store behind them.</summary>
    public static (List<MtpDevice> Devices, IMtpStore Store)? Fake;
    public static IMtpStore Open(string id) => Fake is { } fake ? fake.Store : new WpdStore(id);
#else
    public static IMtpStore Open(string id) => new WpdStore(id);
#endif

    sealed class WpdStore : IMtpStore
    {
        readonly IPortableDevice device;
        readonly IPortableDeviceContent content;
        readonly IPortableDeviceProperties properties;

        public WpdStore(string id)
        {
            try
            {
                device = (IPortableDevice)new PortableDeviceFTM();
                var client = Values();
                Set(client, PInvoke.WPD_CLIENT_NAME, "QuackDroid");
                fixed (char* i = id) device.Open(i, client);
                device.Content(out content);
                content.Properties(out properties);
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { throw new IOException(ex.Message, ex); }
        }

        public void Dispose()
        {
            try { device.Close(); }
            catch (COMException) { } // unplugged
            Marshal.FinalReleaseComObject(properties);
            Marshal.FinalReleaseComObject(content);
            Marshal.FinalReleaseComObject(device);
        }

        static T Do<T>(Func<T> call)
        {
            try { return call(); }
            // A read or write cut off by the cable reports only that it was aborted.
            catch (COMException ex) when ((uint)ex.HResult is 0x800703E3 or 0x8007001F) { throw new IOException(L.T("The device was disconnected."), ex); }
            // Marshalling reports some HRESULTs as other exception types.
            catch (Exception ex) when (ex is COMException or ArgumentException or UnauthorizedAccessException or InvalidCastException) { throw new IOException(ex.Message, ex); }
        }

        static IPortableDeviceValues Values() => (IPortableDeviceValues)new PortableDeviceValues();

        static void Set(IPortableDeviceValues v, PROPERTYKEY key, string value)
        {
            fixed (char* c = value) v.SetStringValue(&key, c);
        }

        static string Text(IPortableDeviceValues v, PROPERTYKEY key)
        {
            PWSTR s;
            try { v.GetStringValue(&key, &s); }
            catch (Exception ex) when (ex is COMException or ArgumentException) { return null; }
            var text = s.ToString();
            Marshal.FreeCoTaskMem((nint)s.Value);
            return text;
        }

        static ulong? Number(IPortableDeviceValues v, PROPERTYKEY key)
        {
            try { v.GetUnsignedLargeIntegerValue(&key, out var n); return n; }
            catch (Exception ex) when (ex is COMException or ArgumentException) { return null; }
        }

        IPortableDeviceValues Read(string id)
        {
            IPortableDeviceValues v;
            fixed (char* i = id) properties.GetValues(i, null, out v);
            return v;
        }

        MtpItem Get(string id)
        {
            var v = Read(id);
            try
            {
                var name = Text(v, PInvoke.WPD_OBJECT_ORIGINAL_FILE_NAME) ?? Text(v, PInvoke.WPD_OBJECT_NAME) ?? throw new IOException("No name for " + id);
                var type = PInvoke.WPD_OBJECT_CONTENT_TYPE;
                Guid kind;
                v.GetGuidValue(&type, &kind);
                var dir = kind == PInvoke.WPD_CONTENT_TYPE_FOLDER || kind == PInvoke.WPD_CONTENT_TYPE_FUNCTIONAL_OBJECT;
                var size = dir ? 0 : (long)(Number(v, PInvoke.WPD_OBJECT_SIZE) ?? throw new IOException("No size for " + name));
                var modified = default(DateTime);
                var date = PInvoke.WPD_OBJECT_DATE_MODIFIED;
                try
                {
                    v.GetValue(&date, out var pv);
                    if (pv.Anonymous.Anonymous.vt == VARENUM.VT_DATE) modified = DateTime.FromOADate(pv.Anonymous.Anonymous.Anonymous.date);
                }
                catch (Exception ex) when (ex is COMException or ArgumentException) { } // storages have none
                return new(id, name, dir, size, modified);
            }
            finally { Marshal.FinalReleaseComObject(v); }
        }

        public List<MtpItem> Children(string id) => Do(() =>
        {
            IEnumPortableDeviceObjectIDs all;
            fixed (char* i = id) content.EnumObjects(0, i, null, out all);
            try
            {
                List<MtpItem> items = [];
                var batch = stackalloc PWSTR[64];
                while (true)
                {
                    uint got = 0;
                    var hr = all.Next(64, batch, ref got);
                    if (hr.Value < 0) Marshal.ThrowExceptionForHR(hr.Value);
                    for (var i = 0; i < got; i++)
                    {
                        var child = batch[i].ToString();
                        Marshal.FreeCoTaskMem((nint)batch[i].Value);
                        // Deleted while the folder was being read.
                        try { items.Add(Get(child)); }
                        catch (COMException ex) when ((uint)ex.HResult is 0x80070490 or 0x80070002 or 0x80042009) { }
                    }
                    // S_FALSE: that was the last of them.
                    if (hr.Value != 0 || got == 0) return items;
                }
            }
            finally { Marshal.FinalReleaseComObject(all); }
        });

        public MtpItem Item(string id)
        {
            try { return Get(id); }
            // ERROR_NOT_FOUND, ERROR_FILE_NOT_FOUND, and what the phone's driver says of a deleted object. Anything else means it cannot be told.
            catch (COMException ex) when ((uint)ex.HResult is 0x80070490 or 0x80070002 or 0x80042009) { return null; }
            catch (FileNotFoundException) { return null; }
            catch (Exception ex) when (ex is COMException or ArgumentException or UnauthorizedAccessException) { throw new IOException(ex.Message, ex); }
        }

        IPortableDeviceValues NewObject(string parent, string name, Guid type)
        {
            var v = Values();
            Set(v, PInvoke.WPD_OBJECT_PARENT_ID, parent);
            Set(v, PInvoke.WPD_OBJECT_NAME, name);
            Set(v, PInvoke.WPD_OBJECT_ORIGINAL_FILE_NAME, name);
            var key = PInvoke.WPD_OBJECT_CONTENT_TYPE;
            v.SetGuidValue(&key, &type);
            return v;
        }

        public string CreateFolder(string parent, string name) => Do(() =>
        {
            PWSTR id;
            content.CreateObjectWithPropertiesOnly(NewObject(parent, name, PInvoke.WPD_CONTENT_TYPE_FOLDER), &id);
            var text = id.ToString();
            Marshal.FreeCoTaskMem((nint)id.Value);
            return text;
        });

        public string Upload(string parent, string name, Stream data, long size, DateTime modified, Action<long> sent, CancellationToken ct) => Do(() =>
        {
            var v = NewObject(parent, name, PInvoke.WPD_CONTENT_TYPE_GENERIC_FILE);
            var key = PInvoke.WPD_OBJECT_SIZE;
            v.SetUnsignedLargeIntegerValue(&key, (ulong)size);
            var date = new PROPVARIANT();
            date.Anonymous.Anonymous.vt = VARENUM.VT_DATE;
            date.Anonymous.Anonymous.Anonymous.date = modified.ToOADate();
            key = PInvoke.WPD_OBJECT_DATE_MODIFIED;
            v.SetValue(&key, in date);
            uint best = 0;
            content.CreateObjectWithPropertiesAndData(v, out var stream, ref best, null);
            var done = false;
            try
            {
                var buffer = new byte[Math.Max(best, 65536u)];
                long total = 0;
                int n;
                while ((n = data.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (total + n > size) throw new IOException(L.T("The file changed while it was copied."));
                    uint wrote = 0;
                    fixed (byte* p = buffer)
                    {
                        var hr = stream.Write(p, (uint)n, &wrote);
                        if (hr.Value < 0) Marshal.ThrowExceptionForHR(hr.Value);
                    }
                    if (wrote != n) throw new IOException(L.T("The device took only part of the file."));
                    sent?.Invoke(total += n);
                }
                if (total != size) throw new IOException(L.T("The file changed while it was copied."));
                ct.ThrowIfCancellationRequested();
                stream.Commit(0);
                done = true;
                PWSTR id;
                ((IPortableDeviceDataStream)stream).GetObjectID(&id);
                var text = id.ToString();
                Marshal.FreeCoTaskMem((nint)id.Value);
                return text;
            }
            finally
            {
                if (!done)
                    try { stream.Revert(); }
                    catch (COMException) { } // unplugged: the device drops it itself
                Marshal.FinalReleaseComObject(stream);
            }
        });

        public void Download(string id, Stream to, Action<long> received, CancellationToken ct) => Do(() =>
        {
            content.Transfer(out var resources);
            var key = PInvoke.WPD_RESOURCE_DEFAULT;
            uint best = 0;
            IStream stream;
            fixed (char* i = id) resources.GetStream(i, &key, 0, ref best, out stream);
            try
            {
                var buffer = new byte[Math.Max(best, 65536u)];
                long total = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    uint n = 0;
                    fixed (byte* p = buffer)
                    {
                        var hr = stream.Read(p, (uint)buffer.Length, &n);
                        if (hr.Value < 0) Marshal.ThrowExceptionForHR(hr.Value);
                    }
                    if (n == 0) return true;
                    to.Write(buffer, 0, (int)n);
                    received?.Invoke(total += n);
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(stream);
                Marshal.FinalReleaseComObject(resources);
            }
        });

        public void Rename(string id, string name) => Do(() =>
        {
            var v = Values();
            Set(v, PInvoke.WPD_OBJECT_ORIGINAL_FILE_NAME, name);
            fixed (char* i = id) properties.SetValues(i, v, out _);
            // SetValues succeeds even when the property did not take: look.
            // Gone under this id: some devices give a renamed file a new one, and the caller looks by name.
            if (Item(id) is { } now && now.Name != name) throw new IOException(L.T("The device would not rename “{0}”.", name));
            return true;
        });

        public void Delete(string id, bool recursive) => Do(() =>
        {
            var ids = (IPortableDevicePropVariantCollection)new PortableDevicePropVariantCollection();
            var value = new PROPVARIANT();
            value.Anonymous.Anonymous.vt = VARENUM.VT_LPWSTR;
            var text = Marshal.StringToCoTaskMemUni(id);
            try
            {
                value.Anonymous.Anonymous.Anonymous.pwszVal = (char*)text;
                ids.Add(in value);
                IPortableDevicePropVariantCollection results = null;
                content.Delete(recursive ? 1u : 0u, ids, ref results);
                // The call succeeds even when the object stayed: look.
                if (Item(id) != null) throw new IOException(L.T("The device would not delete this."));
                return true;
            }
            finally { Marshal.FreeCoTaskMem(text); }
        });

        public (long Total, long Free, bool Fixed) Space(string storageId) => Do(() =>
        {
            var v = Read(storageId);
            try
            {
                var key = PInvoke.WPD_STORAGE_TYPE;
                uint type = 0;
                try { v.GetUnsignedIntegerValue(&key, out type); }
                catch (Exception ex) when (ex is COMException or ArgumentException) { }
                // WPD_STORAGE_TYPE: 1 fixed ROM and 3 fixed RAM; 2 and 4 are removable.
                return ((long)(Number(v, PInvoke.WPD_STORAGE_CAPACITY) ?? 0), (long)(Number(v, PInvoke.WPD_STORAGE_FREE_SPACE_IN_BYTES) ?? 0), type is 1 or 3);
            }
            finally { Marshal.FinalReleaseComObject(v); }
        });
    }
}
