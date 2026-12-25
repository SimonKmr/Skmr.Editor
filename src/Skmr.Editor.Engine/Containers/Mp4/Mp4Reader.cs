namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Reads tracks and frames of MP4 and QuickTime files, independent of the codec.
    /// Only the positions of the frames are kept in memory.
    /// </summary>
    public class Mp4Reader : IVideoContainer, IDisposable
    {
        //https://wiki.multimedia.cx/index.php/QuickTime_container
        //https://developer.apple.com/documentation/quicktime-file-format
        public string Path { get; }

        private readonly Stream stream;
        private Atom[]? atoms;

        /// <summary>The structure of the file, for which the complete file is loaded on the first use</summary>
        public Atom[] Atoms => atoms ??= Read(Path);

        public IReadOnlyList<Mp4SourceTrack> Tracks { get; }

        public Mp4Reader(string path)
        {
            Path = path;
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            try
            {
                Tracks = Mp4MovieParser.ReadTracks(stream);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        /// <summary>Date, device and position of the recording</summary>
        public RecordingInfo ReadRecording()
        {
            stream.Position = 0;
            return Mp4RecordingParser.Read(Mp4MovieParser.ReadMovie(stream));
        }

        public byte[] ReadFrame(Mp4Frame frame)
        {
            var data = new byte[frame.Size];
            stream.Position = frame.Position;
            stream.ReadExactly(data);
            return data;
        }

        public void Dispose()
        {
            stream.Dispose();
            GC.SuppressFinalize(this);
        }

        public Atom[] Read(string path)
        {
            var bytes = File.ReadAllBytes(path);
            ulong index = 0;
            List<Atom> atoms = new List<Atom>();
            Atom atom = null;
            while (index < (ulong)bytes.Length)
            {
                //think this 
                //var atomLength = bytes.ToUInt32((int)index, 0);
                var data = bytes[(int)index..];

                atom = AtomFactory.CreateAtom(data);
                atoms.Add(atom);
                index += atom.Length;
            }
            
            return atoms.ToArray();
        }

        /// <summary>
        /// The frames of each video track one after another, as they are stored in the file.
        /// </summary>
        public Stream[] GetVideoStreams()
        {
            return Tracks.Where(x => x.IsVideo).Select(track =>
            {
                var result = new MemoryStream();
                foreach (var frame in track.Frames) result.Write(ReadFrame(frame));
                result.Position = 0;
                return (Stream)result;
            }).ToArray();
        }

        public void Write()
        {
            throw new NotImplementedException();
        }

        public Atom[] GetLeafAtoms()
        {
            return GetLeafAtoms(Atoms);
        }

        private static Atom[] GetLeafAtoms(Atom[] atoms)
        {
            List<Atom> result = new List<Atom>();
            for (int i = 0; i < atoms.Length; i++)
            {
                if (atoms[i].Children == null)
                {
                    result.Add(atoms[i]);
                }
                else
                {
                    var l = GetLeafAtoms(atoms[i].Children);
                    for (int j = 0; j < l.Length; j++)
                    {
                        result.Add(l[j]);
                    }
                }
            }
            return result.ToArray();
        }


    }
}
