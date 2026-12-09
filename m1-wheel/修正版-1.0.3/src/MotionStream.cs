using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace G7Probe
{
    // Two processes share only this fixed-size file in the installation directory.
    // They never take paths or commands from the file. The sequence is the commit marker.
    internal sealed unsafe class MotionStream : IDisposable
    {
        private const int Header = 16, Slots = 128, Stride = 40;
        private const int Length = Header + Slots * Stride;
        private readonly MemoryMappedFile map;
        private readonly MemoryMappedViewAccessor view;
        private byte* memory;
        private long received;
        internal const string FileName = "motion.bin";

        internal MotionStream(bool create)
        {
            string path = Path.Combine(Install.Root, FileName);
            using (var file = new FileStream(path, create ? FileMode.CreateNew : FileMode.Open,
                FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                if (create) file.SetLength(Length);
                if (file.Length != Length) throw new IOException("Bad motion buffer length");
                map = MemoryMappedFile.CreateFromFile(file, null, Length, MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None, false);
                try
                {
                    view = map.CreateViewAccessor(0, Length);
                    view.SafeMemoryMappedViewHandle.AcquirePointer(ref memory);
                    memory += view.PointerOffset;
                }
                catch
                {
                    if (view != null) view.Dispose();
                    map.Dispose();
                    throw;
                }
            }
        }

        internal long ClientTick { get { return Interlocked.Read(ref *(long*)(memory + 8)); } }
        internal void Beat(long now) { Interlocked.Exchange(ref *(long*)(memory + 8), now); }

        private byte* Slot(long sequence) { return memory + Header + (sequence % Slots) * Stride; }

        internal void Write(Frame f)
        {
            long sequence = Interlocked.Read(ref *(long*)memory) + 1;
            byte* slot = Slot(sequence);
            Interlocked.Exchange(ref *(long*)slot, 0);
            *(long*)(slot + 8) = f.At;
            float* vals = (float*)(slot + 16);
            vals[0] = (float)f.Gyro.X; vals[1] = (float)f.Gyro.Y; vals[2] = (float)f.Gyro.Z;
            vals[3] = (float)f.Accel.X; vals[4] = (float)f.Accel.Y; vals[5] = (float)f.Accel.Z;
            Interlocked.Exchange(ref *(long*)slot, sequence);
            Interlocked.Exchange(ref *(long*)memory, sequence);
        }

        internal bool Drain(Action<Frame> consume)
        {
            long end = Interlocked.Read(ref *(long*)memory);
            if (end - received > Slots) { received = end; return false; }
            while (received < end)
            {
                long sequence = received + 1;
                byte* slot = Slot(sequence);
                if (Interlocked.Read(ref *(long*)slot) != sequence) { received = end; return false; }
                long stamp = *(long*)(slot + 8);
                float* v = (float*)(slot + 16);
                var frame = new Frame(stamp, new Vec(v[0], v[1], v[2]), new Vec(v[3], v[4], v[5]));
                if (Interlocked.Read(ref *(long*)slot) != sequence) { received = end; return false; }
                consume(frame);
                received = sequence;
            }
            return true;
        }

        public void Dispose()
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            view.Dispose();
            map.Dispose();
        }
    }
}
