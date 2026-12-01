using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Principal;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Algosafe.Agent;

/// <summary>
/// Le sélecteur standard de Windows « Sélectionnez des utilisateurs » (IDsObjectPicker, celui des propriétés de sécurité
/// d'un dossier) : parcours de l'Active Directory du domaine, recherche avancée, emplacements. Seuls les comptes
/// d'utilisateurs sont proposés ; on lit leur SID (attribut objectSid). Rien n'est modifié dans l'AD.
/// </summary>
internal static class DomainObjectPicker
{
    /// <summary>Ouvre le sélecteur ; renvoie les personnes choisies, ou une liste vide si l'on annule ou si l'AD est injoignable.</summary>
    public static IReadOnlyList<DomainPerson> PickUsers(IWin32Window owner, bool multiSelect = false)
    {
        if (!DomainDirectory.Available) return [];
        IDsObjectPicker? picker = null;
        IDataObject? data = null;
        var allocated = new List<IntPtr>();
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("17D6CCD8-3B7B-11D2-B9E0-00C04FD8DBF7"), throwOnError: true)!;
            picker = (IDsObjectPicker)Activator.CreateInstance(type)!;

            // Une seule portée : le domaine du poste (et sa forêt via « Emplacements… »), utilisateurs seulement.
            var scope = new DSOP_SCOPE_INIT_INFO
            {
                cbSize = (uint)Marshal.SizeOf<DSOP_SCOPE_INIT_INFO>(),
                flType = DSOP_SCOPE_TYPE_UPLEVEL_JOINED_DOMAIN | DSOP_SCOPE_TYPE_DOWNLEVEL_JOINED_DOMAIN
                         | DSOP_SCOPE_TYPE_ENTERPRISE_DOMAIN | DSOP_SCOPE_TYPE_GLOBAL_CATALOG,
                flScope = DSOP_SCOPE_FLAG_STARTING_SCOPE | DSOP_SCOPE_FLAG_DEFAULT_FILTER_USERS,
                FilterFlags = new DSOP_FILTER_FLAGS
                {
                    Uplevel = new DSOP_UPLEVEL_FILTER_FLAGS { flBothModes = DSOP_FILTER_USERS },
                    flDownlevel = DSOP_DOWNLEVEL_FILTER_USERS,
                },
            };
            var scopePtr = Marshal.AllocHGlobal(Marshal.SizeOf<DSOP_SCOPE_INIT_INFO>());
            allocated.Add(scopePtr);
            Marshal.StructureToPtr(scope, scopePtr, false);

            var attribute = Marshal.StringToHGlobalUni("objectSid");
            allocated.Add(attribute);
            var attributes = Marshal.AllocHGlobal(IntPtr.Size);
            allocated.Add(attributes);
            Marshal.WriteIntPtr(attributes, attribute);

            var init = new DSOP_INIT_INFO
            {
                cbSize = (uint)Marshal.SizeOf<DSOP_INIT_INFO>(),
                pwzTargetComputer = IntPtr.Zero, // le poste local, donc son domaine
                cDsScopeInfos = 1,
                aDsScopeInfos = scopePtr,
                flOptions = multiSelect ? DSOP_FLAG_MULTISELECT : 0,
                cAttributesToFetch = 1,
                apwzAttributeNames = attributes,
            };
            int hr = picker.Initialize(ref init);
            if (hr < 0) { Program.Log($"[Sélecteur AD] Initialize 0x{hr:X8}"); return []; }
            hr = picker.InvokeDialog(owner.Handle, out data);
            if (hr != 0 || data is null) return []; // S_FALSE = annulé
            return Read(data);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or TypeLoadException or ArgumentException or InvalidOperationException)
        {
            Program.Log("[Sélecteur AD] " + ex.Message);
            return [];
        }
        finally
        {
            foreach (var p in allocated) Marshal.FreeHGlobal(p);
            if (data is not null) Marshal.ReleaseComObject(data);
            if (picker is not null) Marshal.ReleaseComObject(picker);
        }
    }

    private static IReadOnlyList<DomainPerson> Read(IDataObject data)
    {
        var format = new FORMATETC
        {
            cfFormat = (short)RegisterClipboardFormatW("CFSTR_DSOP_DS_SELECTION_LIST"),
            ptd = IntPtr.Zero, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL,
        };
        data.GetData(ref format, out var medium);
        var list = new List<DomainPerson>();
        try
        {
            var head = GlobalLock(medium.unionmember);
            if (head == IntPtr.Zero) return [];
            try
            {
                uint count = (uint)Marshal.ReadInt32(head);
                uint fetched = (uint)Marshal.ReadInt32(head, 4);
                // DS_SELECTION commence après les deux ULONG (décalage 8, déjà aligné en 32 et en 64 bits).
                var first = head + 8;
                int size = Marshal.SizeOf<DS_SELECTION>();
                var domain = Environment.UserDomainName;
                for (int i = 0; i < count; i++)
                {
                    var sel = Marshal.PtrToStructure<DS_SELECTION>(first + i * size);
                    string? sid = null;
                    if (fetched >= 1 && sel.pvarFetchedAttributes != IntPtr.Zero
                        && Marshal.GetObjectForNativeVariant(sel.pvarFetchedAttributes) is byte[] bytes && bytes.Length >= 8)
                        sid = new SecurityIdentifier(bytes, 0).Value;
                    var name = Marshal.PtrToStringUni(sel.pwzName) ?? "";
                    var upn = Marshal.PtrToStringUni(sel.pwzUPN);
                    sid ??= ShareForm.SidOf(upn is { Length: > 0 } ? upn : name);
                    if (sid is null) continue;
                    string account;
                    try { account = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
                    catch (SystemException) { account = $"{domain}\\{name}"; }
                    list.Add(new DomainPerson(sid, account, name.Length == 0 ? account : name, null));
                }
            }
            finally { GlobalUnlock(medium.unionmember); }
        }
        finally { ReleaseStgMedium(ref medium); }
        return list;
    }

    // --- Interop (objsel.h) ---

    private const uint DSOP_SCOPE_TYPE_UPLEVEL_JOINED_DOMAIN = 0x00000002;
    private const uint DSOP_SCOPE_TYPE_DOWNLEVEL_JOINED_DOMAIN = 0x00000004;
    private const uint DSOP_SCOPE_TYPE_ENTERPRISE_DOMAIN = 0x00000008;
    private const uint DSOP_SCOPE_TYPE_GLOBAL_CATALOG = 0x00000010;
    private const uint DSOP_SCOPE_FLAG_STARTING_SCOPE = 0x00000001;
    private const uint DSOP_SCOPE_FLAG_DEFAULT_FILTER_USERS = 0x00000040;
    private const uint DSOP_FILTER_USERS = 0x00000002;
    private const uint DSOP_DOWNLEVEL_FILTER_USERS = 0x80000001;
    private const uint DSOP_FLAG_MULTISELECT = 0x00000001;

    [ComImport, Guid("0C87E64E-3B7A-11D2-B9E0-00C04FD8DBF7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDsObjectPicker
    {
        [PreserveSig] int Initialize(ref DSOP_INIT_INFO pInitInfo);
        [PreserveSig] int InvokeDialog(IntPtr hwndParent, out IDataObject? ppdoSelections);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DSOP_UPLEVEL_FILTER_FLAGS
    {
        public uint flBothModes;
        public uint flMixedModeOnly;
        public uint flNativeModeOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DSOP_FILTER_FLAGS
    {
        public DSOP_UPLEVEL_FILTER_FLAGS Uplevel;
        public uint flDownlevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DSOP_SCOPE_INIT_INFO
    {
        public uint cbSize;
        public uint flType;
        public uint flScope;
        public DSOP_FILTER_FLAGS FilterFlags;
        public IntPtr pwzDcName;
        public IntPtr pwzADsPath;
        public int hr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DSOP_INIT_INFO
    {
        public uint cbSize;
        public IntPtr pwzTargetComputer;
        public uint cDsScopeInfos;
        public IntPtr aDsScopeInfos;
        public uint flOptions;
        public uint cAttributesToFetch;
        public IntPtr apwzAttributeNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DS_SELECTION
    {
        public IntPtr pwzName;
        public IntPtr pwzADsPath;
        public IntPtr pwzClass;
        public IntPtr pwzUPN;
        public IntPtr pvarFetchedAttributes;
        public uint flScopeType;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);
}
