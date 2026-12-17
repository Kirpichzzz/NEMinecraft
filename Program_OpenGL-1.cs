using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using OpenTK;
using OpenTK.Graphics;
using OpenTK.Graphics.OpenGL;

namespace MiniCraft
{
    static class Program
    {
        // Без этого Windows с масштабом 125-150% растягивает и размывает окно
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new GameForm());
        }
    }

    public class GameForm : Form
    {
        // Размер мира
        const int WY = 64;                      // высота мира
        const int CHUNK = 16;                   // размер чанка
        const int RADIUS = 6;                   // сколько чанков грузить вокруг игрока
        const int GRID = 16;                    // таблица чанков (степень двойки, больше 2*RADIUS+3)

        double fps, fpsTimer;
        int fpsShown;

        // Типы блоков
        const byte AIR = 0, GRASS = 1, DIRT = 2, BEDROCK = 3, STONE = 5;

        readonly int[][] textures = new int[6][]; // 1 трава верх, 2 земля, 3 бедрок, 4 трава бок, 5 камень

        // OpenGL
        GLControl glc;
        bool glReady, glWasLoaded, firstFrame = true;
        int atlasTex, hudTex;
        Bitmap hudBmp;
        Graphics hudG;
        int hudSig;
        bool hudForce = true;

        // Игрок (px, py, pz - точка под ногами)
        double px, py, pz, vy;
        double yaw, pitch = -0.3;
        bool onGround;

        // Инвентарь: ячейки 0-8 - панель быстрого доступа, 9-35 - рюкзак
        class Slot
        {
            public byte Block;
            public int Count;
        }
        const int MAX_STACK = 64;
        readonly Slot[] inventory = new Slot[36];
        readonly Slot held = new Slot(); // стопка, которую держим мышью
        readonly Bitmap[][] icons = new Bitmap[6][]; // грани значков: верх, лево, право
        int hotbar;
        bool inventoryOpen;
        Point mouse;

        readonly HashSet<Keys> keys = new HashSet<Keys>();
        readonly Timer timer = new Timer();
        readonly Stopwatch clock = Stopwatch.StartNew();
        double lastTime;
        bool mouseCaptured;

        public GameForm()
        {
            Text = "Кубоземье";
            ClientSize = new Size(960, 540);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            KeyPreview = true;
            CreateGlControl();

            GenerateTextures();
            LoadTexture(1, "grass_block_top.png", true);
            LoadTexture(2, "dirt.png", false);
            LoadTexture(3, "bedrock.png", false);
            LoadTexture(4, "grass_block_side.png", false);
            Respawn();
            InitInventory();
            SpawnPigs();

            timer.Interval = 15;
            timer.Tick += GameTick;
            timer.Start();
        }

        // ---------- OpenGL ----------

        void CreateGlControl()
        {
            glc = new GLControl(new GraphicsMode(new ColorFormat(32), 24, 0, 0));
            glc.Dock = DockStyle.Fill;
            glc.BackColor = Color.Black;

            glc.Load += delegate { glc.MakeCurrent(); InitGL(); };
            glc.HandleDestroyed += delegate { glReady = false; };
            glc.HandleCreated += delegate
            {
                // при смене рамки окна (F11) Windows может пересоздать окно и потерять текстуры
                if (glWasLoaded) { glc.MakeCurrent(); InitGL(); }
            };

            // мышь приходит в элемент GLControl, передаём её форме
            glc.MouseDown += (s, e) => OnMouseDown(e);
            glc.MouseMove += (s, e) => OnMouseMove(e);
            glc.MouseWheel += (s, e) => OnMouseWheel(e);
            Controls.Add(glc);
        }

        static void NearestClamp()
        {
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        }

        void InitGL()
        {
            glc.VSync = true;

            GL.ClearColor(0.55f, 0.78f, 1f, 1f);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Lequal);

            GL.Fog(FogParameter.FogMode, (int)FogMode.Linear);
            GL.Fog(FogParameter.FogStart, 50f);
            GL.Fog(FogParameter.FogEnd, 88f);
            GL.Fog(FogParameter.FogColor, new float[] { 0.55f, 0.78f, 1f, 1f });

            // Атлас: четыре текстуры 16x16 в одной полосе 64x16
            byte[] data = new byte[80 * 16 * 4];
            for (int t = 1; t <= 5; t++)
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = textures[t][y * 16 + x];
                        int o = (y * 80 + (t - 1) * 16 + x) * 4;
                        data[o] = (byte)((c >> 16) & 255);
                        data[o + 1] = (byte)((c >> 8) & 255);
                        data[o + 2] = (byte)(c & 255);
                        data[o + 3] = 255;
                    }
            atlasTex = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, atlasTex);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba, 80, 16, 0,
                OpenTK.Graphics.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, data);
            NearestClamp();

            // Текстура для интерфейса создастся при первой отрисовке
            hudTex = GL.GenTexture();
            if (hudG != null) { hudG.Dispose(); hudG = null; }
            if (hudBmp != null) { hudBmp.Dispose(); hudBmp = null; }

            // после пересоздания окна списки команд видеокарты потеряны - строим заново
            foreach (Chunk c in loaded) { c.List = 0; c.Dirty = true; }
            deadLists.Clear();
            firstFrame = true;
            glReady = true;
            glWasLoaded = true;
        }

        // ---------- Мир ----------

        // ---------- Мир: бесконечные чанки ----------

        // Мир делится на столбы 16x16 блоков (чанки). Они создаются вокруг игрока по мере движения,
        // а далёкие выгружаются. Изменённые игроком чанки запоминаются и при возвращении восстанавливаются.
        class Chunk
        {
            public int CX, CZ;
            public byte[] Data = new byte[CHUNK * WY * CHUNK];
            public int MaxY;          // самый высокий непустой блок
            public bool Modified;     // игрок менял блоки
            public bool Dirty = true; // нужно пересобрать картинку (OpenGL)
            public bool Urgent;       // и сделать это сразу, например после ломания блока
            public int List;          // список команд OpenGL
        }

        readonly Chunk[,] grid = new Chunk[GRID, GRID];
        readonly List<Chunk> loaded = new List<Chunk>(); // от ближних к дальним
        readonly Dictionary<long, byte[]> savedChunks = new Dictionary<long, byte[]>();
        readonly List<int> deadLists = new List<int>();
        readonly int seed = new Random().Next(1, 1000000);

        static long ChunkKey(int cx, int cz)
        {
            return ((long)cx << 32) | (uint)cz;
        }

        Chunk ChunkAt(int cx, int cz)
        {
            Chunk c = grid[cx & (GRID - 1), cz & (GRID - 1)];
            return (c != null && c.CX == cx && c.CZ == cz) ? c : null;
        }

        Chunk GetChunk(int x, int z)
        {
            return ChunkAt(x >> 4, z >> 4);
        }

        bool ChunkLoaded(double x, double z)
        {
            return GetChunk((int)Math.Floor(x), (int)Math.Floor(z)) != null;
        }

        static void Touch(Chunk c)
        {
            if (c == null) return;
            c.Dirty = true;
            c.Urgent = true;
        }

        void SetBlock(int x, int y, int z, byte b)
        {
            if (y < 0 || y >= WY) return;
            Chunk c = GetChunk(x, z);
            if (c == null) return;

            int lx = x & 15, lz = z & 15;
            c.Data[(y * CHUNK + lz) * CHUNK + lx] = b;
            c.Modified = true;
            if (b != AIR && y > c.MaxY) c.MaxY = y;

            Touch(c);
            // грани на границе чанка зависят от соседа
            if (lx == 0) Touch(GetChunk(x - 1, z));
            if (lx == 15) Touch(GetChunk(x + 1, z));
            if (lz == 0) Touch(GetChunk(x, z - 1));
            if (lz == 15) Touch(GetChunk(x, z + 1));
        }

        // Высота над самым верхним блоком в колонке (куда можно встать)
        double SurfaceY(double x, double z)
        {
            int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
            for (int y = WY - 1; y >= 0; y--)
                if (GetBlock(ix, y, iz) != AIR) return y + 1;
            return WY;
        }

        // ---------- Рельеф ----------

        static int Hash(int x, int z, int s)
        {
            unchecked
            {
                int h = x * 374761393 + z * 668265263 + s * 1442695041;
                h = (h ^ (h >> 13)) * 1274126177;
                return h ^ (h >> 16);
            }
        }

        static double Lattice(int x, int z, int s)
        {
            return (Hash(x, z, s) & 0xFFFFFF) / (double)0x1000000;
        }

        // Гладкий шум: случайные числа в узлах решётки, между ними плавный переход
        static double ValueNoise(double x, double z, int s)
        {
            int x0 = (int)Math.Floor(x), z0 = (int)Math.Floor(z);
            double fx = x - x0, fz = z - z0;
            fx = fx * fx * (3 - 2 * fx);
            fz = fz * fz * (3 - 2 * fz);
            double a = Lattice(x0, z0, s), b = Lattice(x0 + 1, z0, s);
            double c = Lattice(x0, z0 + 1, s), d = Lattice(x0 + 1, z0 + 1, s);
            return a + (b - a) * fx + (c - a) * fz + (a - b - c + d) * fx * fz;
        }

        // Высота земли в колонке: большие холмы + средние + мелкая неровность.
        // Чтобы поменять рельеф, крутите числа в этом методе.
        int TerrainHeight(int x, int z)
        {
            double n = ValueNoise(x / 80.0, z / 80.0, seed) * 0.55
                     + ValueNoise(x / 32.0, z / 32.0, seed + 1) * 0.30
                     + ValueNoise(x / 11.0, z / 11.0, seed + 2) * 0.15;
            double m = Math.Max(-1, Math.Min(1, (n - 0.5) * 3.2)); // -1..1
            double h = 30 + m * 9 + (m > 0 ? m * m * 14 : 0);      // низины ровнее, горы выше
            return Math.Max(12, Math.Min(WY - 6, (int)h));
        }

        Chunk GenerateChunk(int cx, int cz)
        {
            var c = new Chunk { CX = cx, CZ = cz };

            byte[] saved;
            long key = ChunkKey(cx, cz);
            if (savedChunks.TryGetValue(key, out saved))
            {
                // чанк, который игрок менял раньше, возвращаем как был
                savedChunks.Remove(key);
                c.Data = saved;
                c.Modified = true;
                for (int i = saved.Length - 1; i >= 0; i--)
                    if (saved[i] != AIR) { c.MaxY = i / (CHUNK * CHUNK); break; }
                return c;
            }

            for (int lz = 0; lz < CHUNK; lz++)
                for (int lx = 0; lx < CHUNK; lx++)
                {
                    int h = TerrainHeight(cx * CHUNK + lx, cz * CHUNK + lz);
                    if (h > c.MaxY) c.MaxY = h;
                    for (int y = 0; y <= h; y++)
                    {
                        byte b;
                        if (y == 0) b = BEDROCK;       // дно мира
                        else if (y == h) b = GRASS;    // 1 слой травы
                        else if (y >= h - 3) b = DIRT; // 3 слоя земли
                        else b = STONE;                // ниже камень
                        c.Data[(y * CHUNK + lz) * CHUNK + lx] = b;
                    }
                }
            return c;
        }

        void AddChunk(Chunk c)
        {
            grid[c.CX & (GRID - 1), c.CZ & (GRID - 1)] = c;
            loaded.Add(c);

            // у соседей появились новые видимые или скрытые грани
            Chunk n;
            if ((n = ChunkAt(c.CX - 1, c.CZ)) != null) n.Dirty = true;
            if ((n = ChunkAt(c.CX + 1, c.CZ)) != null) n.Dirty = true;
            if ((n = ChunkAt(c.CX, c.CZ - 1)) != null) n.Dirty = true;
            if ((n = ChunkAt(c.CX, c.CZ + 1)) != null) n.Dirty = true;

            // иногда в новом чанке появляется свинья
            if (!c.Modified && pigs.Count < 14 && aiRandom.Next(7) == 0)
            {
                double x = c.CX * CHUNK + 2 + aiRandom.Next(12) + 0.5;
                double z = c.CZ * CHUNK + 2 + aiRandom.Next(12) + 0.5;
                double y = SurfaceY(x, z);
                if (GetBlock((int)Math.Floor(x), (int)y - 1, (int)Math.Floor(z)) == GRASS)
                {
                    var pig = new Pig { X = x, Y = y, Z = z, Yaw = aiRandom.NextDouble() * Math.PI * 2 };
                    BuildPig(pig);
                    pigs.Add(pig);
                }
            }
        }

        // Загружает чанки вокруг игрока (по 3 за кадр, чтобы не было рывков) и выгружает далёкие
        void UpdateChunks(bool unlimited)
        {
            int pcx = (int)Math.Floor(px) >> 4, pcz = (int)Math.Floor(pz) >> 4;

            // сначала выгрузка, иначе новый чанк может занять ячейку ещё не выгруженного
            for (int i = loaded.Count - 1; i >= 0; i--)
            {
                Chunk c = loaded[i];
                if (Math.Max(Math.Abs(c.CX - pcx), Math.Abs(c.CZ - pcz)) <= RADIUS + 1) continue;

                loaded.RemoveAt(i);
                int gx = c.CX & (GRID - 1), gz = c.CZ & (GRID - 1);
                if (grid[gx, gz] == c) grid[gx, gz] = null;
                if (c.Modified) savedChunks[ChunkKey(c.CX, c.CZ)] = c.Data;
                if (c.List != 0) deadLists.Add(c.List);
            }

            int budget = unlimited ? int.MaxValue : 3;
            for (int d = 0; d <= RADIUS && budget > 0; d++)
                for (int dx = -d; dx <= d && budget > 0; dx++)
                    for (int dz = -d; dz <= d && budget > 0; dz++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != d) continue;
                        if (ChunkAt(pcx + dx, pcz + dz) != null) continue;
                        AddChunk(GenerateChunk(pcx + dx, pcz + dz));
                        budget--;
                    }
        }

        // Свиньи, ушедшие далеко от игрока, пропадают
        void RemoveFarPigs()
        {
            for (int i = pigs.Count - 1; i >= 0; i--)
            {
                double dx = pigs[i].X - px, dz = pigs[i].Z - pz;
                if (dx * dx + dz * dz > 110 * 110) pigs.RemoveAt(i);
            }
        }

        void GenerateTextures()
        {
            var rnd = new Random(7);
            // Палитры: несколько оттенков дают "крупнопиксельный" вид
            int[] greens = { Rgb(72, 112, 48), Rgb(84, 130, 54), Rgb(96, 146, 62), Rgb(110, 160, 70) };
            int[] browns = { Rgb(92, 62, 42), Rgb(116, 80, 52), Rgb(138, 96, 62), Rgb(166, 120, 80) };
            int[] grays = { Rgb(40, 40, 42), Rgb(68, 68, 70), Rgb(98, 98, 100), Rgb(136, 136, 138) };
            int[] stones = { Rgb(112, 112, 114), Rgb(124, 124, 126), Rgb(136, 136, 138), Rgb(148, 148, 150) };

            for (int t = 1; t <= 5; t++) textures[t] = new int[16 * 16];

            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    int i = y * 16 + x;
                    textures[1][i] = greens[rnd.Next(4)];
                    textures[2][i] = rnd.Next(20) == 0 ? Rgb(132, 128, 122) : browns[rnd.Next(4)]; // камешки
                    textures[3][i] = grays[rnd.Next(4)];
                    textures[5][i] = rnd.Next(10) == 0 ? Rgb(90, 90, 92) : stones[rnd.Next(4)];
                }

            // Бок травы: земля, а сверху неровная зелёная "бахрома"
            Array.Copy(textures[2], textures[4], 256);
            for (int x = 0; x < 16; x++)
            {
                int depth = 2 + rnd.Next(3);
                for (int y = 0; y < depth; y++)
                    textures[4][y * 16 + x] = greens[rnd.Next(4)];
                textures[4][depth * 16 + x] = browns[0]; // тень под травой
            }
        }

        // Берёт PNG из папки textures рядом с exe. Если файла нет, остаётся своя текстура.
        void LoadTexture(int id, string file, bool greenTint)
        {
            string path = System.IO.Path.Combine(Application.StartupPath, "textures", file);
            if (!System.IO.File.Exists(path)) return;

            using (var img = new Bitmap(path))
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        Color c = img.GetPixel(x * img.Width / 16, y * img.Height / 16);
                        // верх травы часто хранится серым, поэтому красим его в зелёный
                        textures[id][y * 16 + x] = greenTint
                            ? Rgb(c.R * 124 / 255, c.G * 189 / 255, c.B * 107 / 255)
                            : Rgb(c.R, c.G, c.B);
                    }
        }

        static int Rgb(int r, int g, int b)
        {
            r = Math.Max(0, Math.Min(255, r));
            g = Math.Max(0, Math.Min(255, g));
            b = Math.Max(0, Math.Min(255, b));
            return (r << 16) | (g << 8) | b;
        }

        byte GetBlock(int x, int y, int z)
        {
            if (y < 0 || y >= WY) return AIR;
            Chunk c = GetChunk(x, z);
            return c == null ? AIR : c.Data[(y * CHUNK + (z & 15)) * CHUNK + (x & 15)];
        }

        // ---------- Свиньи ----------

        enum Mood { Idle, Walk, Flee }

        class Pig
        {
            public double X, Y, Z, VY, Yaw, Timer, Step;
            public bool OnGround;
            public Mood Mood;
            public PigBox[] Boxes; // части тела в координатах самой свиньи
        }

        struct PigBox
        {
            public double X1, Y1, Z1, X2, Y2, Z2;
            public int Part; // 0 тело, 1 голова, 2 пятачок, 3 ноги, уши, хвост

            public PigBox(double x1, double y1, double z1, double x2, double y2, double z2, int part)
            {
                X1 = x1; Y1 = y1; Z1 = z1; X2 = x2; Y2 = y2; Z2 = z2; Part = part;
            }
        }

        readonly List<Pig> pigs = new List<Pig>();
        readonly Random aiRandom = new Random();

        void SpawnPigs()
        {
            for (int i = 0; i < 3; i++)
            {
                double sx = 0.5 + (i - 1) * 3;
                var pig = new Pig { X = sx, Y = SurfaceY(sx, 5.5), Z = 5.5, Yaw = Math.PI };
                BuildPig(pig);
                pigs.Add(pig);
            }
        }

        void BuildPig(Pig pig)
        {
            double swing = Math.Sin(pig.Step) * 0.1; // качание ног при ходьбе
            pig.Boxes = new[]
            {
                new PigBox(-0.32, 0.25, -0.50, 0.32, 0.75, 0.35, 0),
                new PigBox(-0.24, 0.42, 0.30, 0.24, 0.88, 0.70, 1),
                new PigBox(-0.11, 0.48, 0.70, 0.11, 0.65, 0.80, 2),
                new PigBox(-0.24, 0.88, 0.40, -0.12, 1.00, 0.50, 3),
                new PigBox(0.12, 0.88, 0.40, 0.24, 1.00, 0.50, 3),
                new PigBox(-0.04, 0.58, -0.62, 0.04, 0.68, -0.50, 3),
                new PigBox(-0.28, 0, 0.17 + swing, -0.12, 0.25, 0.32 + swing, 3),
                new PigBox(0.12, 0, 0.17 - swing, 0.28, 0.25, 0.32 - swing, 3),
                new PigBox(-0.28, 0, -0.47 - swing, -0.12, 0.25, -0.32 - swing, 3),
                new PigBox(0.12, 0, -0.47 + swing, 0.28, 0.25, -0.32 + swing, 3)
            };
        }

        bool PigCollides(double x, double y, double z)
        {
            for (int bx = (int)Math.Floor(x - 0.35); bx <= (int)Math.Floor(x + 0.35); bx++)
                for (int by = (int)Math.Floor(y); by <= (int)Math.Floor(y + 0.9); by++)
                    for (int bz = (int)Math.Floor(z - 0.35); bz <= (int)Math.Floor(z + 0.35); bz++)
                        if (GetBlock(bx, by, bz) != AIR) return true;
            return false;
        }

        // Есть ли впереди опора не ниже чем на 3 блока (чтобы не прыгать с края мира)
        bool HasGround(double x, double y, double z)
        {
            for (int d = 0; d <= 3; d++)
                if (GetBlock((int)Math.Floor(x), (int)Math.Floor(y) - d, (int)Math.Floor(z)) != AIR) return true;
            return false;
        }

        // ИИ: стоит, гуляет, убегает после удара, идёт за игроком с травой в руке
        void UpdatePig(Pig pig, double dt)
        {
            if (!ChunkLoaded(pig.X, pig.Z)) return; // свинья за пределами загруженного мира стоит
            double toX = px - pig.X, toZ = pz - pig.Z;
            double distance = Math.Sqrt(toX * toX + toZ * toZ);
            bool follow = pig.Mood != Mood.Flee && distance < 8 &&
                          inventory[hotbar].Count > 0 && inventory[hotbar].Block == GRASS;

            pig.Timer -= dt;
            if (pig.Timer <= 0)
            {
                // решаем, что делать дальше
                pig.Mood = aiRandom.Next(2) == 0 ? Mood.Idle : Mood.Walk;
                pig.Timer = 1 + aiRandom.NextDouble() * 3;
                if (pig.Mood == Mood.Walk) pig.Yaw = aiRandom.NextDouble() * Math.PI * 2;
            }

            double speed = pig.Mood == Mood.Flee ? 4 : pig.Mood == Mood.Walk ? 1.2 : 0;
            if (follow)
            {
                pig.Yaw = Math.Atan2(toX, toZ);
                speed = distance > 1.8 ? 2 : 0;
            }

            bool moved = false;
            if (speed > 0)
            {
                double nx = pig.X + Math.Sin(pig.Yaw) * speed * dt;
                double nz = pig.Z + Math.Cos(pig.Yaw) * speed * dt;
                double aheadX = pig.X + Math.Sin(pig.Yaw) * 0.6;
                double aheadZ = pig.Z + Math.Cos(pig.Yaw) * 0.6;

                if (!ChunkLoaded(aheadX, aheadZ) || (pig.OnGround && !HasGround(aheadX, pig.Y, aheadZ)))
                    pig.Yaw += Math.PI; // обрыв - разворачиваемся
                else if (!PigCollides(nx, pig.Y, nz))
                {
                    pig.X = nx;
                    pig.Z = nz;
                    moved = true;
                }
                else if (pig.OnGround)
                {
                    if (!PigCollides(nx, pig.Y + 1.05, nz)) pig.VY = 7.5; // запрыгиваем на блок
                    else pig.Yaw += Math.PI / 2 + aiRandom.NextDouble(); // обходим стену
                }
                else moved = true; // ждём, пока прыжок поднимет над блоком
            }

            pig.VY = Math.Max(pig.VY - 25 * dt, -20);
            pig.OnGround = false;
            double ny = pig.Y + pig.VY * dt;
            if (!PigCollides(pig.X, ny, pig.Z)) pig.Y = ny;
            else
            {
                if (pig.VY < 0)
                {
                    pig.Y = Math.Floor(ny) + 1;
                    pig.OnGround = true;
                }
                pig.VY = 0;
            }

            if (pig.Y < -20) { pig.X = 0.5; pig.Z = 0.5; pig.Y = SurfaceY(0.5, 0.5); }

            pig.Step = moved ? pig.Step + speed * dt * 6 : 0;
            BuildPig(pig);
        }

        // Пересечение луча с отрезком одной оси
        static bool Slab(double o, double d, double min, double max, ref double near, ref double far, ref int axis, int current)
        {
            if (Math.Abs(d) < 1e-9) return o >= min && o <= max;
            double t1 = (min - o) / d, t2 = (max - o) / d;
            if (t1 > t2) { double t = t1; t1 = t2; t2 = t; }
            if (t1 > near) { near = t1; axis = current; }
            if (t2 < far) far = t2;
            return near <= far;
        }

        // Ищет ближайшую свинью на луче ближе maxDist и возвращает цвет точки
        Pig RaycastPigs(double ox, double oy, double oz, double dx, double dy, double dz,
                        double maxDist, out double dist, out int color)
        {
            Pig result = null;
            dist = maxDist;
            color = 0;

            foreach (Pig pig in pigs)
            {
                // быстро отсеиваем лучи, которые проходят далеко от свиньи
                double cx = pig.X - ox, cy = pig.Y + 0.5 - oy, cz = pig.Z - oz;
                double along = cx * dx + cy * dy + cz * dz;
                if (cx * cx + cy * cy + cz * cz - along * along > 1.2) continue;

                // переводим луч в координаты свиньи
                double sin = Math.Sin(pig.Yaw), cos = Math.Cos(pig.Yaw);
                double lx = -cx * cos + cz * sin, lz = -cx * sin - cz * cos, ly = oy - pig.Y;
                double vx = dx * cos - dz * sin, vz = dx * sin + dz * cos;

                foreach (PigBox box in pig.Boxes)
                {
                    double near = 0, far = dist;
                    int axis = 1;
                    if (!Slab(lx, vx, box.X1, box.X2, ref near, ref far, ref axis, 0)) continue;
                    if (!Slab(ly, dy, box.Y1, box.Y2, ref near, ref far, ref axis, 1)) continue;
                    if (!Slab(lz, vz, box.Z1, box.Z2, ref near, ref far, ref axis, 2)) continue;
                    if (near >= dist) continue;

                    dist = near;
                    result = pig;
                    color = PigColor(box, lx + vx * near, ly + dy * near, lz + vz * near, axis, vz);
                }
            }
            return result;
        }

        static int PigColor(PigBox box, double x, double y, double z, int axis, double vz)
        {
            double light = axis == 1 ? 1.0 : axis == 0 ? 0.8 : 0.68;
            int r = 232, g = 150, b = 160;

            if (box.Part == 3) { r = 196; g = 112; b = 128; }
            else if (box.Part == 2)
            {
                r = 245; g = 175; b = 180;
                if (axis == 2 && vz < 0 && Math.Abs(Math.Abs(x) - 0.05) < 0.022 && Math.Abs(y - 0.565) < 0.035)
                { r = 110; g = 55; b = 70; } // ноздри
            }
            else if (box.Part == 1)
            {
                if (axis == 2 && vz < 0 && Math.Abs(Math.Abs(x) - 0.14) < 0.045 && Math.Abs(y - 0.74) < 0.045)
                { r = 35; g = 25; b = 30; } // глаза
            }
            else if (Math.Sin(x * 11 + 1) * Math.Sin(y * 9) * Math.Sin(z * 8) > 0.3)
            { r = 170; g = 96; b = 110; } // пятна на боках

            return Rgb((int)(r * light), (int)(g * light), (int)(b * light));
        }

        // ---------- Луч по вокселям (алгоритм DDA) ----------

        struct Hit
        {
            public int X, Y, Z;      // блок, в который попали
            public int NX, NY, NZ;   // нормаль грани
            public double Dist;
            public byte Block;
        }

        bool Raycast(double ox, double oy, double oz,
                     double dx, double dy, double dz,
                     double maxDist, out Hit hit)
        {
            hit = new Hit();
            int x = (int)Math.Floor(ox), y = (int)Math.Floor(oy), z = (int)Math.Floor(oz);
            int sx = dx > 0 ? 1 : -1, sy = dy > 0 ? 1 : -1, sz = dz > 0 ? 1 : -1;

            double tdx = dx == 0 ? 1e30 : Math.Abs(1 / dx);
            double tdy = dy == 0 ? 1e30 : Math.Abs(1 / dy);
            double tdz = dz == 0 ? 1e30 : Math.Abs(1 / dz);

            double tx = (dx > 0 ? x + 1 - ox : ox - x) * tdx;
            double ty = (dy > 0 ? y + 1 - oy : oy - y) * tdy;
            double tz = (dz > 0 ? z + 1 - oz : oz - z) * tdz;

            while (true)
            {
                double dist;
                int nx = 0, ny = 0, nz = 0;

                if (tx < ty && tx < tz) { x += sx; dist = tx; tx += tdx; nx = -sx; }
                else if (ty < tz) { y += sy; dist = ty; ty += tdy; ny = -sy; }
                else { z += sz; dist = tz; tz += tdz; nz = -sz; }

                if (dist > maxDist) return false;

                byte b = GetBlock(x, y, z);
                if (b != AIR)
                {
                    hit.X = x; hit.Y = y; hit.Z = z;
                    hit.NX = nx; hit.NY = ny; hit.NZ = nz;
                    hit.Dist = dist;
                    hit.Block = b;
                    return true;
                }
            }
        }

        // ---------- Рендер (OpenGL) ----------

        void RenderGL()
        {
            if (!glReady || !glc.IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            int w = glc.ClientSize.Width, h = glc.ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            glc.MakeCurrent();
            GL.Viewport(0, 0, w, h);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

            UpdateMeshes();

            // Камера
            double cosP = Math.Cos(pitch);
            double fx = Math.Sin(yaw) * cosP, fy = Math.Sin(pitch), fz = Math.Cos(yaw) * cosP;
            double ex = px, ey = py + 1.62, ez = pz;

            Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView((float)(75 * Math.PI / 180), (float)w / h, 0.1f, 150f);
            // В нашем мире вправо = +X, а в OpenGL координаты "зеркальные", поэтому отражаем картинку по горизонтали
            proj.M11 = -proj.M11;
            Matrix4 view = Matrix4.LookAt(new Vector3((float)ex, (float)ey, (float)ez),
                new Vector3((float)(ex + fx), (float)(ey + fy), (float)(ez + fz)), Vector3.UnitY);

            GL.MatrixMode(MatrixMode.Projection);
            GL.LoadMatrix(ref proj);
            GL.MatrixMode(MatrixMode.Modelview);
            GL.LoadMatrix(ref view);

            GL.Disable(EnableCap.Blend);
            GL.Enable(EnableCap.DepthTest);
            GL.Enable(EnableCap.Fog);

            // Блоки
            GL.Enable(EnableCap.Texture2D);
            GL.BindTexture(TextureTarget.Texture2D, atlasTex);
            GL.Color3(1f, 1f, 1f);
            DrawChunks(ex, ez);
            GL.Disable(EnableCap.Texture2D);

            // Рамка вокруг блока, на который смотрим (если перед ним нет свиньи)
            Hit target;
            bool hasTarget = Raycast(ex, ey, ez, fx, fy, fz, 6, out target);
            if (hasTarget)
            {
                double pigDist;
                int pigColor;
                if (RaycastPigs(ex, ey, ez, fx, fy, fz, target.Dist, out pigDist, out pigColor) != null) hasTarget = false;
            }
            if (hasTarget && !inventoryOpen) DrawOutline(target.X, target.Y, target.Z);

            foreach (Pig pig in pigs) DrawPig(pig);

            DrawHud(w, h);
            glc.SwapBuffers();
        }

        // Для каждого чанка видимые грани блоков собираются в один список команд OpenGL.
        // Пересобирается только тот чанк, где что-то изменилось.
        void UpdateMeshes()
        {
            foreach (int id in deadLists) GL.DeleteLists(id, 1);
            deadLists.Clear();

            int budget = firstFrame ? int.MaxValue : 4;
            firstFrame = false;

            foreach (Chunk c in loaded)
            {
                if (!c.Dirty) continue;
                if (!c.Urgent && budget <= 0) continue;
                if (!c.Urgent) budget--;
                RebuildChunk(c);
            }
        }

        void RebuildChunk(Chunk c)
        {
            c.Dirty = false;
            c.Urgent = false;
            if (c.List == 0) c.List = GL.GenLists(1);

            int ox = c.CX * CHUNK, oz = c.CZ * CHUNK;

            GL.NewList(c.List, ListMode.Compile);
            GL.Begin(BeginMode.Quads);
            for (int y = 0; y <= c.MaxY; y++)
                for (int lz = 0; lz < CHUNK; lz++)
                    for (int lx = 0; lx < CHUNK; lx++)
                    {
                        byte b = c.Data[(y * CHUNK + lz) * CHUNK + lx];
                        if (b == AIR) continue;

                        int x = ox + lx, z = oz + lz;
                        int top = b == GRASS ? 1 : b;
                        int side = b == GRASS ? 4 : b;
                        int bottom = b == GRASS ? 2 : b;

                        if (GetBlock(x, y + 1, z) == AIR)
                            Face(top, 1.0f, x, y + 1, z, x, y + 1, z + 1, x + 1, y + 1, z + 1, x + 1, y + 1, z);
                        if (y > 0 && GetBlock(x, y - 1, z) == AIR)
                            Face(bottom, 0.5f, x, y, z, x + 1, y, z, x + 1, y, z + 1, x, y, z + 1);
                        if (GetBlock(x + 1, y, z) == AIR)
                            Face(side, 0.75f, x + 1, y, z, x + 1, y + 1, z, x + 1, y + 1, z + 1, x + 1, y, z + 1);
                        if (GetBlock(x - 1, y, z) == AIR)
                            Face(side, 0.75f, x, y, z + 1, x, y + 1, z + 1, x, y + 1, z, x, y, z);
                        if (GetBlock(x, y, z + 1) == AIR)
                            Face(side, 0.62f, x + 1, y, z + 1, x + 1, y + 1, z + 1, x, y + 1, z + 1, x, y, z + 1);
                        if (GetBlock(x, y, z - 1) == AIR)
                            Face(side, 0.62f, x, y, z, x, y + 1, z, x + 1, y + 1, z, x + 1, y, z);
                    }
            GL.End();
            GL.EndList();
        }

        void DrawChunks(double ex, double ez)
        {
            double hx = Math.Sin(yaw), hz = Math.Cos(yaw);
            foreach (Chunk c in loaded)
            {
                if (c.List == 0) continue;
                double dx = c.CX * CHUNK + 8 - ex, dz = c.CZ * CHUNK + 8 - ez;
                if (dx * hx + dz * hz < -14) continue; // чанк позади камеры
                GL.CallList(c.List);
            }
        }

        // Одна грань: углы по порядку - левый нижний, левый верхний, правый верхний, правый нижний
        static void Face(int tex, float shade,
                         int ax, int ay, int az, int bx, int by, int bz,
                         int cx, int cy, int cz, int dx, int dy, int dz)
        {
            float u0 = (tex - 1) / 5f + 0.0015f, u1 = tex / 5f - 0.0015f;
            GL.Color3(shade, shade, shade);
            GL.TexCoord2(u0, 1f); V(ax, ay, az);
            GL.TexCoord2(u0, 0f); V(bx, by, bz);
            GL.TexCoord2(u1, 0f); V(cx, cy, cz);
            GL.TexCoord2(u1, 1f); V(dx, dy, dz);
        }

        static void V(float x, float y, float z)
        {
            GL.Vertex3(x, y, z);
        }

        static void Line(float ax, float ay, float az, float bx, float by, float bz)
        {
            GL.Vertex3(ax, ay, az);
            GL.Vertex3(bx, by, bz);
        }

        void DrawOutline(int bx, int by, int bz)
        {
            const float e = 0.004f;
            float x0 = bx - e, y0 = by - e, z0 = bz - e;
            float x1 = bx + 1 + e, y1 = by + 1 + e, z1 = bz + 1 + e;

            GL.LineWidth(2f);
            GL.Color3(0f, 0f, 0f);
            GL.Begin(BeginMode.Lines);
            Line(x0, y0, z0, x1, y0, z0); Line(x1, y0, z0, x1, y0, z1);
            Line(x1, y0, z1, x0, y0, z1); Line(x0, y0, z1, x0, y0, z0);
            Line(x0, y1, z0, x1, y1, z0); Line(x1, y1, z0, x1, y1, z1);
            Line(x1, y1, z1, x0, y1, z1); Line(x0, y1, z1, x0, y1, z0);
            Line(x0, y0, z0, x0, y1, z0); Line(x1, y0, z0, x1, y1, z0);
            Line(x1, y0, z1, x1, y1, z1); Line(x0, y0, z1, x0, y1, z1);
            GL.End();
        }

        // ---------- Свиньи (рисование) ----------

        static void Tint(int r, int g, int b, float k)
        {
            GL.Color3(r * k / 255f, g * k / 255f, b * k / 255f);
        }

        static void DrawBox(PigBox box, int r, int g, int b)
        {
            float x1 = (float)box.X1, y1 = (float)box.Y1, z1 = (float)box.Z1;
            float x2 = (float)box.X2, y2 = (float)box.Y2, z2 = (float)box.Z2;

            GL.Begin(BeginMode.Quads);
            Tint(r, g, b, 1.0f);
            V(x1, y2, z1); V(x1, y2, z2); V(x2, y2, z2); V(x2, y2, z1);
            Tint(r, g, b, 0.5f);
            V(x1, y1, z1); V(x2, y1, z1); V(x2, y1, z2); V(x1, y1, z2);
            Tint(r, g, b, 0.8f);
            V(x2, y1, z1); V(x2, y2, z1); V(x2, y2, z2); V(x2, y1, z2);
            V(x1, y1, z1); V(x1, y1, z2); V(x1, y2, z2); V(x1, y2, z1);
            Tint(r, g, b, 0.68f);
            V(x1, y1, z2); V(x2, y1, z2); V(x2, y2, z2); V(x1, y2, z2);
            V(x1, y1, z1); V(x1, y2, z1); V(x2, y2, z1); V(x2, y1, z1);
            GL.End();
        }

        // Плоское пятно на поверхности (глаза, ноздри, пятна на боках). Одна из осей должна совпадать.
        static void Patch(float x1, float y1, float z1, float x2, float y2, float z2, int r, int g, int b, float k)
        {
            Tint(r, g, b, k);
            GL.Begin(BeginMode.Quads);
            if (y1 == y2) { V(x1, y1, z1); V(x1, y1, z2); V(x2, y1, z2); V(x2, y1, z1); }
            else if (x1 == x2) { V(x1, y1, z1); V(x1, y2, z1); V(x1, y2, z2); V(x1, y1, z2); }
            else { V(x1, y1, z1); V(x1, y2, z1); V(x2, y2, z1); V(x2, y1, z1); }
            GL.End();
        }

        void DrawPig(Pig pig)
        {
            GL.PushMatrix();
            GL.Translate((float)pig.X, (float)pig.Y, (float)pig.Z);
            GL.Rotate((float)(pig.Yaw * 180 / Math.PI), 0f, 1f, 0f);

            foreach (PigBox box in pig.Boxes)
            {
                if (box.Part == 2) DrawBox(box, 245, 175, 180);
                else if (box.Part == 3) DrawBox(box, 196, 112, 128);
                else DrawBox(box, 232, 150, 160);
            }

            // пятна на спине и боках
            Patch(-0.20f, 0.754f, -0.30f, -0.02f, 0.754f, -0.10f, 170, 96, 110, 1.0f);
            Patch(0.05f, 0.754f, 0.00f, 0.25f, 0.754f, 0.20f, 170, 96, 110, 1.0f);
            Patch(0.324f, 0.40f, -0.40f, 0.324f, 0.65f, -0.10f, 170, 96, 110, 0.8f);
            Patch(-0.324f, 0.35f, -0.20f, -0.324f, 0.60f, 0.10f, 170, 96, 110, 0.8f);
            // глаза и ноздри
            Patch(0.095f, 0.695f, 0.704f, 0.185f, 0.785f, 0.704f, 35, 25, 30, 1.0f);
            Patch(-0.185f, 0.695f, 0.704f, -0.095f, 0.785f, 0.704f, 35, 25, 30, 1.0f);
            Patch(0.035f, 0.55f, 0.804f, 0.065f, 0.58f, 0.804f, 110, 55, 70, 1.0f);
            Patch(-0.065f, 0.55f, 0.804f, -0.035f, 0.58f, 0.804f, 110, 55, 70, 1.0f);

            GL.PopMatrix();
        }

        // ---------- Интерфейс поверх 3D ----------
        // Прицел, инвентарь и текст рисуются обычным GDI+ в прозрачную картинку,
        // которая загружается в видеокарту и накладывается на весь экран.

        int HudSignature(int w, int h)
        {
            unchecked
            {
                int sig = 17;
                sig = sig * 31 + w;
                sig = sig * 31 + h;
                sig = sig * 31 + hotbar;
                sig = sig * 31 + (inventoryOpen ? 1 : 0);
                sig = sig * 31 + (mouseCaptured ? 1 : 0);
                sig = sig * 31 + fpsShown;
                sig = sig * 31 + (int)Math.Floor(px) * 131 + (int)Math.Floor(py) * 17 + (int)Math.Floor(pz);
                sig = sig * 31 + held.Block * 100 + held.Count;
                for (int i = 0; i < inventory.Length; i++)
                    sig = sig * 31 + inventory[i].Block * 100 + inventory[i].Count;
                if (inventoryOpen) sig = sig * 31 + mouse.X * 7919 + mouse.Y;
                return sig;
            }
        }

        void DrawHud(int w, int h)
        {
            GL.Disable(EnableCap.DepthTest);
            GL.Disable(EnableCap.Fog);
            GL.Enable(EnableCap.Texture2D);
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
            GL.BindTexture(TextureTarget.Texture2D, hudTex);

            if (hudBmp == null || hudBmp.Width != w || hudBmp.Height != h)
            {
                if (hudG != null) hudG.Dispose();
                if (hudBmp != null) hudBmp.Dispose();
                hudBmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                hudG = Graphics.FromImage(hudBmp);
                GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba, w, h, 0,
                    OpenTK.Graphics.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
                NearestClamp();
                hudForce = true;
            }

            // картинку интерфейса перерисовываем только когда в ней что-то изменилось
            int sig = HudSignature(w, h);
            if (hudForce || sig != hudSig)
            {
                hudForce = false;
                hudSig = sig;

                hudG.Clear(Color.Transparent);
                DrawHudGraphics(hudG, w, h);

                System.Drawing.Imaging.BitmapData bits = hudBmp.LockBits(new Rectangle(0, 0, w, h),
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, w, h,
                    OpenTK.Graphics.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, bits.Scan0);
                hudBmp.UnlockBits(bits);
            }

            GL.MatrixMode(MatrixMode.Projection);
            GL.LoadIdentity();
            GL.Ortho(0, 1, 1, 0, -1, 1);
            GL.MatrixMode(MatrixMode.Modelview);
            GL.LoadIdentity();

            GL.Color4(1f, 1f, 1f, 1f);
            GL.Begin(BeginMode.Quads);
            GL.TexCoord2(0f, 0f); GL.Vertex2(0f, 0f);
            GL.TexCoord2(1f, 0f); GL.Vertex2(1f, 0f);
            GL.TexCoord2(1f, 1f); GL.Vertex2(1f, 1f);
            GL.TexCoord2(0f, 1f); GL.Vertex2(0f, 1f);
            GL.End();

            GL.Disable(EnableCap.Blend);
            GL.Disable(EnableCap.Texture2D);
        }

        void DrawHudGraphics(Graphics g, int width, int height)
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            if (!inventoryOpen)
            {
                // Прицел
                int cx = width / 2, cy = height / 2;
                g.DrawLine(Pens.White, cx - 10, cy, cx + 10, cy);
                g.DrawLine(Pens.White, cx, cy - 10, cx, cy + 10);
            }

            DrawInventory(g);

            string help = mouseCaptured
                ? "WASD - ходить, Пробел - прыжок, Shift - бег, ЛКМ - сломать, ПКМ - поставить\n" +
                  "1-9 или колесо - выбор, E - инвентарь, R - в начало, F11 - весь экран, Esc - отпустить мышь\n" +
                  "FPS: " + fpsShown + ", XYZ: " + (int)Math.Floor(px) + " " + (int)Math.Floor(py) + " " + (int)Math.Floor(pz)
                : inventoryOpen
                    ? "ЛКМ - взять/положить, ПКМ - половина/по одному, Shift+клик - перенести, E - закрыть"
                    : "Кликните по окну, чтобы играть";
            g.DrawString(help, Font, Brushes.Black, 11, 11);
            g.DrawString(help, Font, Brushes.White, 10, 10);
        }

        // ---------- Инвентарь ----------

        void InitInventory()
        {
            for (int i = 0; i < inventory.Length; i++) inventory[i] = new Slot();
            AddItem(GRASS, 16);
            AddItem(DIRT, 32);
            AddItem(STONE, 16);

            for (byte block = GRASS; block <= STONE; block++)
            {
                int top = block;
                int side = block == GRASS ? 4 : block;
                icons[block] = new[] { MakeFace(top, 1.0), MakeFace(side, 0.75), MakeFace(side, 0.55) };
            }
        }

        Bitmap MakeFace(int tex, double light)
        {
            var bmp = new Bitmap(16, 16);
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    int c = textures[tex][y * 16 + x];
                    bmp.SetPixel(x, y, Color.FromArgb(
                        (int)(((c >> 16) & 255) * light),
                        (int)(((c >> 8) & 255) * light),
                        (int)((c & 255) * light)));
                }
            return bmp;
        }

        // Кладёт блоки в инвентарь и возвращает, сколько не поместилось
        int AddItem(byte block, int count)
        {
            count = AddToRange(block, count, 0, 36, false); // сначала в начатые стопки
            return AddToRange(block, count, 0, 36, true);   // потом в пустые ячейки
        }

        int AddToRange(byte block, int count, int from, int to, bool empty)
        {
            for (int i = from; i < to && count > 0; i++)
            {
                Slot slot = inventory[i];
                if (empty ? slot.Count != 0 : slot.Count == 0 || slot.Block != block) continue;

                int n = Math.Min(count, MAX_STACK - slot.Count);
                slot.Block = block;
                slot.Count += n;
                count -= n;
            }
            return count;
        }

        int SlotSize()
        {
            return Math.Max(32, Math.Min(ClientSize.Width / 18, ClientSize.Height / 10));
        }

        // Где на экране находится ячейка. Используется и для рисования, и для кликов.
        Rectangle SlotRect(int i)
        {
            int size = SlotSize();
            int x = ClientSize.Width / 2 - size * 9 / 2 + (i % 9) * size;
            int y;
            if (!inventoryOpen) y = ClientSize.Height - size - 10;
            else
            {
                int top = ClientSize.Height / 2 - size * 2;
                y = i < 9 ? top + size * 3 + size / 3 : top + (i / 9 - 1) * size;
            }
            return new Rectangle(x, y, size, size);
        }

        void DrawInventory(Graphics g)
        {
            int size = SlotSize();

            if (inventoryOpen)
            {
                using (var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                    g.FillRectangle(shade, ClientRectangle);

                Rectangle first = SlotRect(9), last = SlotRect(8);
                var panel = Rectangle.FromLTRB(first.Left - 12, first.Top - 36, last.Right + 12, last.Bottom + 12);
                using (var back = new SolidBrush(Color.FromArgb(235, 45, 52, 64)))
                    g.FillRectangle(back, panel);
                g.DrawRectangle(Pens.Black, panel);
                g.DrawString("Инвентарь", Font, Brushes.White, panel.Left + 10, panel.Top + 10);
            }

            int visible = inventoryOpen ? 36 : 9;
            using (var cell = new SolidBrush(Color.FromArgb(170, 28, 32, 40)))
            using (var hover = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
            using (var border = new Pen(Color.FromArgb(110, 125, 145), 2))
            using (var active = new Pen(Color.Gold, 4))
            {
                for (int i = 0; i < visible; i++)
                {
                    Rectangle r = SlotRect(i);
                    g.FillRectangle(cell, r);
                    if (inventoryOpen && r.Contains(mouse)) g.FillRectangle(hover, r);
                    g.DrawRectangle(border, r);
                    DrawStack(g, inventory[i], r);
                }
                g.DrawRectangle(active, SlotRect(hotbar));
            }

            if (inventoryOpen && held.Count > 0)
                DrawStack(g, held, new Rectangle(mouse.X - size / 2, mouse.Y - size / 2, size, size));
        }

        // Значок - кубик из трёх граней и количество в углу
        void DrawStack(Graphics g, Slot slot, Rectangle r)
        {
            if (slot.Count == 0) return;

            float s = r.Width * 0.7f;
            float x = r.X + (r.Width - s) / 2, y = r.Y + (r.Height - s) / 2;
            Bitmap[] faces = icons[slot.Block];

            g.DrawImage(faces[0], new[] { new PointF(x, y + s / 4), new PointF(x + s / 2, y), new PointF(x + s / 2, y + s / 2) });
            g.DrawImage(faces[1], new[] { new PointF(x, y + s / 4), new PointF(x + s / 2, y + s / 2), new PointF(x, y + s * 3 / 4) });
            g.DrawImage(faces[2], new[] { new PointF(x + s / 2, y + s / 2), new PointF(x + s, y + s / 4), new PointF(x + s / 2, y + s) });

            string text = slot.Count.ToString();
            SizeF t = g.MeasureString(text, Font);
            g.DrawString(text, Font, Brushes.Black, r.Right - t.Width, r.Bottom - t.Height);
            g.DrawString(text, Font, Brushes.White, r.Right - t.Width - 1, r.Bottom - t.Height - 1);
        }

        void ClickInventory(MouseButtons button)
        {
            if (button != MouseButtons.Left && button != MouseButtons.Right) return;

            for (int i = 0; i < 36; i++)
            {
                if (!SlotRect(i).Contains(mouse)) continue;
                Slot slot = inventory[i];

                if ((ModifierKeys & Keys.Shift) != 0 && held.Count == 0)
                {
                    // быстрый перенос между панелью и рюкзаком
                    if (slot.Count == 0) return;
                    int from = i < 9 ? 9 : 0, to = i < 9 ? 36 : 9;
                    int rest = AddToRange(slot.Block, slot.Count, from, to, false);
                    slot.Count = AddToRange(slot.Block, rest, from, to, true);
                }
                else if (held.Count == 0)
                {
                    // взять всю стопку или половину
                    int n = button == MouseButtons.Left ? slot.Count : (slot.Count + 1) / 2;
                    held.Block = slot.Block;
                    held.Count = n;
                    slot.Count -= n;
                }
                else if (slot.Count == 0 || slot.Block == held.Block)
                {
                    // положить всё или одну штуку
                    int n = button == MouseButtons.Left ? held.Count : 1;
                    n = Math.Min(n, MAX_STACK - slot.Count);
                    slot.Block = held.Block;
                    slot.Count += n;
                    held.Count -= n;
                }
                else
                {
                    // в ячейке другой блок - меняем местами
                    byte block = slot.Block;
                    int count = slot.Count;
                    slot.Block = held.Block;
                    slot.Count = held.Count;
                    held.Block = block;
                    held.Count = count;
                }
                return;
            }
        }

        void ToggleInventory()
        {
            if (!inventoryOpen)
            {
                inventoryOpen = true;
                CaptureMouse(false);
                mouse = PointToClient(Cursor.Position);
            }
            else
            {
                if (held.Count > 0) held.Count = AddItem(held.Block, held.Count);
                inventoryOpen = false;
                CaptureMouse(true);
            }
            keys.Clear();
            keys.Add(Keys.E); // чтобы удержание E не открывало и закрывало окно без конца
        }

        // ---------- Физика ----------

        void Respawn()
        {
            px = 0.5;
            pz = 0.5;
            vy = 0;
            UpdateChunks(true);        // сначала загружаем мир вокруг точки старта
            py = SurfaceY(px, pz);
            while (Collides(px, py, pz)) py++; // если в начале что-то построено, встаём сверху
        }

        // Пересекается ли тело игрока с блоком
        bool Collides(double x, double y, double z)
        {
            for (int bx = (int)Math.Floor(x - 0.3); bx <= (int)Math.Floor(x + 0.3); bx++)
                for (int by = (int)Math.Floor(y); by <= (int)Math.Floor(y + 1.8); by++)
                    for (int bz = (int)Math.Floor(z - 0.3); bz <= (int)Math.Floor(z + 0.3); bz++)
                        if (GetBlock(bx, by, bz) != AIR) return true;
            return false;
        }

        void Update(double dt)
        {
            double mx = 0, mz = 0;
            if (inventoryOpen) keys.RemoveWhere(k => k != Keys.E);
            if (keys.Contains(Keys.W)) { mx += Math.Sin(yaw); mz += Math.Cos(yaw); }
            if (keys.Contains(Keys.S)) { mx -= Math.Sin(yaw); mz -= Math.Cos(yaw); }
            if (keys.Contains(Keys.D)) { mx += Math.Cos(yaw); mz -= Math.Sin(yaw); }
            if (keys.Contains(Keys.A)) { mx -= Math.Cos(yaw); mz += Math.Sin(yaw); }

            double len = Math.Sqrt(mx * mx + mz * mz);
            if (len > 0)
            {
                double speed = keys.Contains(Keys.ShiftKey) ? 7 : 4.3;
                mx = mx / len * speed * dt;
                mz = mz / len * speed * dt;
                if (!Collides(px + mx, py, pz)) px += mx;
                if (!Collides(px, py, pz + mz)) pz += mz;
            }

            if (onGround && keys.Contains(Keys.Space)) vy = 8;
            vy = Math.Max(vy - 25 * dt, -20);

            onGround = false;
            double ny = py + vy * dt;
            if (!Collides(px, ny, pz)) py = ny;
            else
            {
                if (vy < 0)
                {
                    py = Math.Floor(ny) + 1; // встали на блок
                    onGround = true;
                }
                vy = 0;
            }

            if (py < -20) Respawn(); // упали за край мира
        }

        void GameTick(object sender, EventArgs e)
        {
            try { Frame(); }
            catch (Exception ex)
            {
                timer.Stop();
                CaptureMouse(false);
                MessageBox.Show(ex.ToString(), "Ошибка");
            }
        }

        void Frame()
        {
            double now = clock.Elapsed.TotalSeconds;
            double frame = now - lastTime;
            double dt = Math.Min(frame, 0.2);
            lastTime = now;
            if (frame > 0) fps = fps * 0.9 + 0.1 / frame; // сглаженный счётчик кадров
            fpsTimer += frame;
            if (fpsTimer > 0.5) { fpsTimer = 0; fpsShown = (int)fps; }

            if (WindowState == FormWindowState.Minimized) return;

            if (mouseCaptured)
            {
                Point center = PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2));
                int dx = Cursor.Position.X - center.X;
                int dy = Cursor.Position.Y - center.Y;
                yaw += dx * 0.003;
                pitch = Math.Max(-1.55, Math.Min(1.55, pitch - dy * 0.003));
                Cursor.Position = center;
            }

            UpdateChunks(false);
            RemoveFarPigs();

            // физика мелкими шагами, чтобы при низком FPS не проваливаться сквозь блоки
            for (; dt > 0; dt -= 0.02)
            {
                double step = Math.Min(dt, 0.02);
                Update(step);
                foreach (Pig pig in pigs) UpdatePig(pig, step);
            }
            RenderGL();
        }

        // ---------- Управление ----------

        void CaptureMouse(bool on)
        {
            if (mouseCaptured == on) return;
            mouseCaptured = on;
            if (on)
            {
                Cursor.Position = PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2));
                Cursor.Hide();
            }
            else Cursor.Show();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (inventoryOpen)
            {
                mouse = e.Location;
                ClickInventory(e.Button);
                return;
            }
            if (!mouseCaptured) { CaptureMouse(true); return; }

            double cosP = Math.Cos(pitch);
            double dx = Math.Sin(yaw) * cosP, dy = Math.Sin(pitch), dz = Math.Cos(yaw) * cosP;
            Hit h;
            bool hitBlock = Raycast(px, py + 1.62, pz, dx, dy, dz, 6, out h);

            double pigDist;
            int pigColor;
            Pig pig = RaycastPigs(px, py + 1.62, pz, dx, dy, dz, hitBlock ? h.Dist : 4, out pigDist, out pigColor);
            if (pig != null)
            {
                if (e.Button == MouseButtons.Left)
                {
                    // свинья подпрыгивает и убегает от игрока
                    pig.Mood = Mood.Flee;
                    pig.Timer = 3;
                    pig.Yaw = Math.Atan2(pig.X - px, pig.Z - pz);
                    pig.VY = 6;
                }
                return;
            }
            if (!hitBlock) return;

            if (e.Button == MouseButtons.Left)
            {
                // бедрок не ломается; при полном инвентаре блок остаётся на месте
                if (h.Block != BEDROCK && AddItem(h.Block, 1) == 0)
                {
                    SetBlock(h.X, h.Y, h.Z, AIR);
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                int x = h.X + h.NX, y = h.Y + h.NY, z = h.Z + h.NZ;
                Slot slot = inventory[hotbar];
                if (slot.Count > 0 && y >= 0 && y < WY && GetChunk(x, z) != null && GetBlock(x, y, z) == AIR)
                {
                    SetBlock(x, y, z, slot.Block);
                    // не ставим блок в себя и в свинью
                    if (Collides(px, py, pz) || pigs.Exists(q => PigCollides(q.X, q.Y, q.Z))) SetBlock(x, y, z, AIR);
                    else
                    {
                        slot.Count--;
                    }
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            mouse = e.Location;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            hotbar = (hotbar + (e.Delta > 0 ? 8 : 1)) % 9;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            bool firstPress = keys.Add(e.KeyCode);

            if (e.KeyCode == Keys.E && firstPress) ToggleInventory();
            else if (e.KeyCode == Keys.Escape)
            {
                if (inventoryOpen) ToggleInventory();
                else CaptureMouse(false);
            }
            if (e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D9) hotbar = e.KeyCode - Keys.D1;
            if (e.KeyCode == Keys.R) Respawn();
            if (e.KeyCode == Keys.F11) ToggleFullscreen();
        }

        void ToggleFullscreen()
        {
            bool full = FormBorderStyle == FormBorderStyle.None;
            WindowState = FormWindowState.Normal; // иначе панель задач может остаться поверх
            FormBorderStyle = full ? FormBorderStyle.Sizable : FormBorderStyle.None;
            WindowState = full ? FormWindowState.Normal : FormWindowState.Maximized;
            if (mouseCaptured)
                Cursor.Position = PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2));
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            keys.Remove(e.KeyCode);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            keys.Clear();
            CaptureMouse(false);
        }
    }
}
