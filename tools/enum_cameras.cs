using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

[ComImport, Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86")]
class SystemDeviceEnum { }

[ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICreateDevEnum {
    int CreateClassEnumerator([In] ref Guid clsid, out IEnumMoniker enumMoniker, int flags);
}

[ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyBag {
    int Read([MarshalAs(UnmanagedType.LPWStr)] string propName, out object value, IntPtr errorLog);
    int Write([MarshalAs(UnmanagedType.LPWStr)] string propName, object value);
}

class EnumCameras {
    static void Main() {
        Guid category = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");
        object com = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86")));
        ICreateDevEnum devEnum = (ICreateDevEnum)com;
        IEnumMoniker enumMoniker;
        int hr = devEnum.CreateClassEnumerator(ref category, out enumMoniker, 0);
        if (hr != 0 || enumMoniker == null) {
            Console.WriteLine("No video input devices (hr=" + hr + ")");
            return;
        }
        IMoniker[] monikers = new IMoniker[1];
        IntPtr fetched = Marshal.AllocCoTaskMem(4);
        while (enumMoniker.Next(1, monikers, fetched) == 0) {
            IMoniker moniker = monikers[0];
            string name = null, path = null;
            try {
                Guid iid = typeof(IPropertyBag).GUID;
                object bagObject;
                moniker.BindToStorage(null, null, ref iid, out bagObject);
                IPropertyBag bag = (IPropertyBag)bagObject;
                object value;
                if (bag.Read("FriendlyName", out value, IntPtr.Zero) == 0) name = value as string;
                if (bag.Read("DevicePath", out value, IntPtr.Zero) == 0) path = value as string;
            } catch (Exception e) {
                name = "<err " + e.Message + ">";
            }
            Console.WriteLine("Device: " + name + " | " + path);
            Marshal.ReleaseComObject(moniker);
        }
        Marshal.FreeCoTaskMem(fetched);
        Marshal.ReleaseComObject(enumMoniker);
    }
}
