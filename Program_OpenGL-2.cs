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
        const int SHAPED0 = 46; // с этого номера идут блоки особой формы: полублоки, ступени, заборы, люки

        readonly int[][] textures = new int[54][]; // 1 трава верх, 2 земля, 3 бедрок, 4 трава бок, 5 камень, 6-37 древесина, 38-53 шерсть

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
        readonly Bitmap[][] icons = new Bitmap[142][]; // грани значков: верх, лево, право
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
            Text = "Craft&Main";
            ClientSize = new Size(960, 540);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            KeyPreview = true;
            CreateGlControl();

            GenerateTextures();
            GenerateWoodTextures();
            GenerateClothTextures();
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
            byte[] data = new byte[1024 * 16 * 4];
            for (int t = 1; t <= 53; t++)
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = textures[t][y * 16 + x];
                        int o = (y * 1024 + (t - 1) * 16 + x) * 4;
                        data[o] = (byte)((c >> 16) & 255);
                        data[o + 1] = (byte)((c >> 8) & 255);
                        data[o + 2] = (byte)(c & 255);
                        data[o + 3] = 255;
                    }
            atlasTex = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, atlasTex);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba, 1024, 16, 0,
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
            public byte[] Meta = new byte[CHUNK * WY * CHUNK]; // положение блока: сторона, перевёрнут, открыт
            public int MaxY;          // самый высокий непустой блок
            public bool Modified;     // игрок менял блоки
            public bool Dirty = true; // нужно пересобрать картинку (OpenGL)
            public bool Urgent;       // и сделать это сразу, например после ломания блока
            public int List;          // список команд OpenGL
        }

        readonly Chunk[,] grid = new Chunk[GRID, GRID];
        readonly List<Chunk> loaded = new List<Chunk>(); // от ближних к дальним
        readonly Dictionary<long, Chunk> savedChunks = new Dictionary<long, Chunk>();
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
            SetBlock(x, y, z, b, 0);
        }

        void SetBlock(int x, int y, int z, byte b, byte meta)
        {
            if (y < 0 || y >= WY) return;
            Chunk c = GetChunk(x, z);
            if (c == null) return;

            int lx = x & 15, lz = z & 15;
            c.Data[(y * CHUNK + lz) * CHUNK + lx] = b;
            c.Meta[(y * CHUNK + lz) * CHUNK + lx] = meta;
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

            Chunk saved;
            long key = ChunkKey(cx, cz);
            if (savedChunks.TryGetValue(key, out saved))
            {
                // чанк, который игрок менял раньше, возвращаем как был
                savedChunks.Remove(key);
                saved.Dirty = true;
                saved.Urgent = false;
                return saved;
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
            // деревья: смотрим и клетки за краем чанка, потому что крона соседнего дерева может заходить к нам
            for (int tz = cz * CHUNK - TREE_MARGIN; tz < cz * CHUNK + CHUNK + TREE_MARGIN; tz++)
                for (int tx = cx * CHUNK - TREE_MARGIN; tx < cx * CHUNK + CHUNK + TREE_MARGIN; tx++)
                    if (IsTreeRoot(tx, tz)) PlaceTree(c, tx, tz);
            return c;
        }

        // ---------- Деревья и древесина ----------

        // Восемь пород. У каждой три блока: бревно, доски, листва.
        // Номера блоков: бревно 6+3w, доски 7+3w, листва 8+3w. Номера текстур: 6+4w ... 9+4w.
        const int TREE_MARGIN = 4; // на сколько клеток крона может выходить за край чанка

        static readonly string[] WoodNames =
        {
            "Дуб", "Ель", "Берёза", "Акация", "Тёмный дуб", "Сакура", "Мангровое дерево", "Бледное дерево"
        };
        static readonly int[] BarkCol =
        {
            Rgb(104, 82, 48), Rgb(70, 52, 34), Rgb(214, 212, 200), Rgb(126, 106, 86),
            Rgb(56, 42, 28), Rgb(88, 60, 72), Rgb(96, 48, 40), Rgb(186, 178, 170)
        };
        static readonly int[] PlankCol =
        {
            Rgb(176, 142, 86), Rgb(122, 92, 56), Rgb(204, 186, 128), Rgb(186, 98, 52),
            Rgb(74, 52, 30), Rgb(226, 170, 176), Rgb(150, 58, 50), Rgb(222, 214, 204)
        };
        static readonly int[] LeafCol =
        {
            Rgb(70, 132, 46), Rgb(44, 92, 64), Rgb(118, 160, 64), Rgb(130, 140, 40),
            Rgb(40, 96, 36), Rgb(240, 150, 190), Rgb(50, 104, 48), Rgb(150, 170, 150)
        };

        static byte LogBlock(int w) { return (byte)(6 + w * 3); }
        static byte PlankBlock(int w) { return (byte)(7 + w * 3); }
        static byte LeafBlock(int w) { return (byte)(8 + w * 3); }
        static bool IsLog(byte b) { return b >= 6 && b <= 29 && (b - 6) % 3 == 0; }
        static bool IsLeaf(byte b) { return b >= 6 && b <= 29 && (b - 6) % 3 == 2; }

        // Какие текстуры у граней блока: верх, бока, низ
        static void BlockTextures(int b, out int top, out int side, out int bottom)
        {
            if (b >= 6 && b <= 29)
            {
                int w = (b - 6) / 3, part = (b - 6) % 3;
                int baseTex = 6 + w * 4;
                if (part == 0) { top = baseTex + 1; side = baseTex; bottom = baseTex + 1; }
                else if (part == 1) { top = side = bottom = baseTex + 2; }
                else { top = side = bottom = baseTex + 3; }
            }
            else if (b >= 30 && b <= 45) { top = side = bottom = b + 8; } // шерсть
            else if (b >= SHAPED0) { top = side = bottom = MaterialTex((b - SHAPED0) % 24); }
            else if (b == GRASS) { top = 1; side = 4; bottom = 2; }
            else { top = side = bottom = b; }
        }

        static string BlockName(byte b)
        {
            switch (b)
            {
                case GRASS: return "Трава";
                case DIRT: return "Земля";
                case BEDROCK: return "Бедрок";
                case STONE: return "Камень";
            }
            if (b >= 6 && b <= 29)
            {
                int part = (b - 6) % 3;
                return WoodNames[(b - 6) / 3] + ": " + (part == 0 ? "бревно" : part == 1 ? "доски" : "листва");
            }
            if (b >= SHAPED0)
            {
                int shape = (b - SHAPED0) / 24, m = (b - SHAPED0) % 24;
                string mat = m < 8 ? WoodNames[m] : "Шерсть (" + ClothNames[m - 8] + ")";
                string[] shapeNames = { "полублок", "ступени", "забор", "люк" };
                return mat + ": " + shapeNames[shape];
            }
            if (b >= 30 && b <= 45) return "Шерсть: " + ClothNames[b - 30];
            return "";
        }

        static int Shade(int c, double k)
        {
            return Rgb((int)(((c >> 16) & 255) * k), (int)(((c >> 8) & 255) * k), (int)((c & 255) * k));
        }

        void GenerateWoodTextures()
        {
            var rnd = new Random(31);
            for (int w = 0; w < 8; w++)
            {
                int side = 6 + w * 4, end = side + 1, planks = side + 2, leaves = side + 3;
                for (int t = side; t <= leaves; t++) textures[t] = new int[16 * 16];
                int bark = BarkCol[w], plank = PlankCol[w], leaf = LeafCol[w];

                // кора: вертикальные полосы разной яркости и тёмные трещинки
                double[] streak = new double[16];
                for (int x = 0; x < 16; x++) streak[x] = 0.78 + rnd.NextDouble() * 0.4;
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double k = streak[x] * (0.92 + rnd.NextDouble() * 0.16);
                        if (rnd.Next(14) == 0) k *= 0.7;
                        textures[side][y * 16 + x] = Shade(bark, k);
                    }
                if (w == 2) // у берёзы на белой коре тёмные чёрточки
                    for (int i = 0; i < 9; i++)
                    {
                        int bx = rnd.Next(16), by = rnd.Next(16), len = 2 + rnd.Next(3);
                        for (int d = 0; d < len; d++) textures[side][by * 16 + (bx + d) % 16] = Rgb(52, 50, 48);
                    }

                // торец: годовые кольца, по краю кора
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int ring = Math.Max(Math.Abs(2 * x - 15), Math.Abs(2 * y - 15)) / 2; // 0..7
                        double noise = (rnd.NextDouble() - 0.5) * 0.1;
                        textures[end][y * 16 + x] = ring >= 7
                            ? Shade(bark, 0.9 + noise)
                            : Shade(plank, (ring % 2 == 0 ? 1.0 : 0.8) + noise);
                    }

                // доски: четыре широкие доски, у каждой свой стык, волокна идут вдоль доски, есть сучки
                double[] grain = new double[16];
                for (int y = 0; y < 16; y++) grain[y] = 0.9 + rnd.NextDouble() * 0.2;
                int[] joint = { 5 + rnd.Next(6), 10 + rnd.Next(5), 2 + rnd.Next(6), 8 + rnd.Next(6) };
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int board = y / 4, row = y % 4;
                        double k = grain[y] * (0.94 + ((x + board * 7) / 5 % 2) * 0.06); // чередуются светлые и тёмные отрезки
                        if (row == 3) k *= 0.68;       // шов между досками
                        else if (row == 0) k *= 1.08;  // светлая кромка
                        if (x == joint[board]) k *= 0.75; // стык двух кусков доски
                        k *= 0.97 + rnd.NextDouble() * 0.06;
                        textures[planks][y * 16 + x] = Shade(plank, k);
                    }
                for (int i = 0; i < 3; i++) // сучки
                {
                    int kx = rnd.Next(1, 14), ky = rnd.Next(16);
                    if (ky % 4 == 3) ky--;
                    textures[planks][ky * 16 + kx] = Shade(plank, 0.6);
                    textures[planks][ky * 16 + kx + 1] = Shade(plank, 0.72);
                }

                // листва: пёстрая россыпь оттенков
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double r = rnd.NextDouble();
                        double k = r < 0.2 ? 0.6 : r < 0.55 ? 0.85 : r < 0.85 ? 1.0 : 1.18;
                        textures[leaves][y * 16 + x] = Shade(leaf, k);
                    }
            }
        }

        // ---------- Цветная шерсть (16 цветов) ----------
        // Блоки 30-45, текстуры 38-53.

        static readonly string[] ClothNames =
        {
            "белая", "оранжевая", "пурпурная", "голубая", "жёлтая", "салатовая", "розовая", "тёмно-серая",
            "светло-серая", "бирюзовая", "фиолетовая", "синяя", "коричневая", "зелёная", "красная", "чёрная"
        };
        static readonly int[] ClothCol =
        {
            Rgb(236, 236, 232), Rgb(226, 132, 44), Rgb(178, 62, 190), Rgb(112, 170, 224),
            Rgb(240, 200, 40), Rgb(118, 196, 40), Rgb(240, 150, 180), Rgb(64, 66, 70),
            Rgb(160, 160, 160), Rgb(40, 150, 160), Rgb(110, 40, 180), Rgb(50, 50, 170),
            Rgb(110, 70, 40), Rgb(94, 124, 34), Rgb(170, 48, 44), Rgb(24, 24, 28)
        };

        void GenerateClothTextures()
        {
            var rnd = new Random(77);
            for (int n = 0; n < 16; n++)
            {
                int[] tex = textures[38 + n] = new int[16 * 16];
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        // ткань сплетена из нитей: клетки 2x2 чередуются, нить идёт то вдоль, то поперёк
                        bool over = ((x / 2) + (y / 2)) % 2 == 0;
                        double k = over ? 1.0 : 0.88;
                        k += ((over ? x % 2 : y % 2) == 0) ? 0.04 : -0.04; // выпуклость нити
                        k *= 0.96 + rnd.NextDouble() * 0.08;
                        tex[y * 16 + x] = Shade(ClothCol[n], k);
                    }
            }
        }

        // Есть ли в этой клетке корень дерева. Решение зависит только от координат и зерна мира,
        // поэтому дерево выглядит одинаково, из какого бы чанка его ни строили.
        bool RawTreeRoot(int x, int z)
        {
            double forest = ValueNoise(x / 45.0, z / 45.0, seed + 5);
            int divisor = forest > 0.58 ? 14 : forest > 0.45 ? 45 : 170; // густой лес, редколесье, одиночки
            return ((Hash(x, z, seed + 7) & 0xFFFF) % divisor) == 0;
        }

        bool IsTreeRoot(int x, int z)
        {
            // не сажаем деревья вплотную друг к другу
            return RawTreeRoot(x, z) && !RawTreeRoot(x - 1, z) && !RawTreeRoot(x, z - 1)
                   && !RawTreeRoot(x - 1, z - 1) && !RawTreeRoot(x + 1, z - 1);
        }

        // Какая порода растёт в этом месте: 0 дуб, 1 ель, 2 берёза, 3 акация, 4 тёмный дуб, 5 сакура, 6 мангровое, 7 бледное
        int TreeSpecies(int x, int z, int h)
        {
            if (h <= 26) return 6; // низины - мангровые заросли
            if (h >= 46) return 1; // горы - ельник

            double v = ValueNoise(x / 55.0, z / 55.0, seed + 13);
            v = Math.Max(0, Math.Min(0.999, 0.5 + (v - 0.5) * 2.4));
            int[] regions = { 0, 2, 1, 4, 5, 3, 7 };
            int w = regions[(int)(v * regions.Length)];
            if ((Hash(x, z, seed + 17) & 7) == 0) w = 0; // изредка дуб попадается среди любых деревьев
            return w;
        }

        // Строит дерево, но записывает только те блоки, которые попадают в чанк c
        void PlaceTree(Chunk c, int tx, int tz)
        {
            int h = TerrainHeight(tx, tz);
            if (h < 18 || h > 52) return;

            int w = TreeSpecies(tx, tz, h);
            int hr = Hash(tx, tz, seed + 21) & 0xFFFF;

            // форма кроны - эллипсоид (у ели конус): минимум и разброс высоты ствола, центр, радиус и высота кроны
            int minT, varT;
            double cy, R, Ry;
            switch (w)
            {
                case 0: minT = 4; varT = 3; cy = 0.0; R = 2.7; Ry = 2.5; break;
                case 1: minT = 6; varT = 4; cy = 0.0; R = 3.0; Ry = 3.0; break;
                case 2: minT = 5; varT = 3; cy = 0.5; R = 2.1; Ry = 2.7; break;
                case 3: minT = 4; varT = 3; cy = 0.6; R = 3.5; Ry = 1.3; break;
                case 4: minT = 5; varT = 2; cy = -0.4; R = 3.4; Ry = 2.3; break;
                case 5: minT = 4; varT = 2; cy = 0.0; R = 3.4; Ry = 2.5; break;
                case 6: minT = 5; varT = 2; cy = 0.0; R = 3.0; Ry = 2.2; break;
                default: minT = 5; varT = 3; cy = -0.2; R = 3.4; Ry = 2.1; break;
            }

            int trunk = minT + hr % varT;
            int top = h + trunk; // высота самого верхнего бревна
            int ox = c.CX * CHUNK, oz = c.CZ * CHUNK;
            byte leaf = LeafBlock(w), log = LogBlock(w);

            // листва
            for (int dy = -7; dy <= 3; dy++)
                for (int dz = -3; dz <= 3; dz++)
                    for (int dx = -3; dx <= 3; dx++)
                    {
                        int x = tx + dx, z = tz + dz, y = top + dy;
                        int lx = x - ox, lz = z - oz;
                        if (lx < 0 || lx >= CHUNK || lz < 0 || lz >= CHUNK || y < 1 || y >= WY) continue;

                        double d2 = dx * dx + dz * dz;
                        bool inside;
                        if (w == 1)
                        {
                            int layer = 1 - dy; // 0 у макушки, дальше вниз
                            if (layer < 0 || layer > trunk - 2) continue;
                            double r = 0.5 + layer * 0.6;
                            if (r > 3.3) r = 3.3;
                            if (layer > 1 && layer % 2 == 1) r -= 1.0; // слои шире и уже по очереди, как лапы
                            inside = d2 <= r * r;
                        }
                        else
                        {
                            double ey = (dy - cy) / Ry;
                            inside = d2 / (R * R) + ey * ey <= 1.0;
                        }
                        if (!inside) continue;
                        if (dx == 0 && dz == 0 && dy <= 0) continue; // здесь ствол

                        // дырки в кроне, у бледного дерева их больше
                        if ((Hash(x, z, seed + y * 131) >> 4) % (w == 7 ? 3 : 8) == 0) continue;

                        int idx = (y * CHUNK + lz) * CHUNK + lx;
                        byte cur = c.Data[idx];
                        if (cur == AIR || IsLeaf(cur))
                        {
                            c.Data[idx] = leaf;
                            if (y > c.MaxY) c.MaxY = y;
                        }
                    }

            // ствол
            int tlx = tx - ox, tlz = tz - oz;
            if (tlx >= 0 && tlx < CHUNK && tlz >= 0 && tlz < CHUNK)
                for (int y = h + 1; y <= top && y < WY; y++)
                {
                    c.Data[(y * CHUNK + tlz) * CHUNK + tlx] = log;
                    if (y > c.MaxY) c.MaxY = y;
                }

            // у мангрового дерева ствол стоит на корнях по четырём сторонам
            if (w == 6)
            {
                int[] rx = { 1, -1, 0, 0 }, rz = { 0, 0, 1, -1 };
                for (int i = 0; i < 4; i++)
                {
                    int x = tx + rx[i], z = tz + rz[i];
                    int lx = x - ox, lz = z - oz;
                    if (lx < 0 || lx >= CHUNK || lz < 0 || lz >= CHUNK) continue;
                    int from = Math.Max(TerrainHeight(x, z) + 1, h - 2);
                    for (int y = from; y <= h + 1 && y < WY; y++)
                    {
                        c.Data[(y * CHUNK + lz) * CHUNK + lx] = log;
                        if (y > c.MaxY) c.MaxY = y;
                    }
                }
            }
        }

        // Клавиша C: распилить выбранное в панели бревно на 4 доски той же породы
        void SawLog()
        {
            Slot slot = inventory[hotbar];
            if (slot.Count == 0 || !IsLog(slot.Block)) return;
            byte planks = (byte)(slot.Block + 1);
            if (FreeSpace(planks) < 4) return;
            slot.Count--;
            AddItem(planks, 4);
        }

        int FreeSpace(byte block)
        {
            int space = 0;
            foreach (Slot sl in inventory)
            {
                if (sl.Count == 0) space += MAX_STACK;
                else if (sl.Block == block) space += MAX_STACK - sl.Count;
            }
            return space;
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
                if (c.Modified) savedChunks[ChunkKey(c.CX, c.CZ)] = c;
                if (c.List != 0) { deadLists.Add(c.List); c.List = 0; }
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

        // ---------- Блоки особой формы ----------
        // Полублоки, ступени, заборы и люки есть для всех восьми пород дерева и всех 16 цветов шерсти.
        // Номер блока = 46 + форма * 24 + материал. Форма: 0 полублок, 1 ступени, 2 забор, 3 люк.
        // Материал: 0-7 доски пород дерева, 8-23 шерсть.
        // Положение блока (сторона, вверх ногами, открыт ли люк) хранится в байте meta рядом с блоком.

        readonly double[,] boxes = new double[16, 6]; // части блока: x1, y1, z1, x2, y2, z2 в долях клетки

        static bool IsFull(byte b) { return b != AIR && b < SHAPED0; }
        static bool IsSlab(byte b) { return b >= SHAPED0 && (b - SHAPED0) / 24 == 0; }
        static bool IsFence(byte b) { return b >= SHAPED0 && (b - SHAPED0) / 24 == 2; }
        static bool IsTrapdoor(byte b) { return b >= SHAPED0 && (b - SHAPED0) / 24 == 3; }
        static int MaterialTex(int m) { return m < 8 ? 8 + 4 * m : 38 + (m - 8); }
        static byte MaterialBase(int m) { return m < 8 ? PlankBlock(m) : (byte)(30 + (m - 8)); }

        static int DirIndex(int dx, int dz)
        {
            if (dz > 0) return 0; // 0 - к +Z, 1 - к +X, 2 - к -Z, 3 - к -X
            if (dx > 0) return 1;
            if (dz < 0) return 2;
            return 3;
        }

        int FacingFromYaw()
        {
            int f = (int)Math.Round(yaw / (Math.PI / 2));
            return ((f % 4) + 4) % 4;
        }

        byte GetMeta(int x, int y, int z)
        {
            if (y < 0 || y >= WY) return 0;
            Chunk c = GetChunk(x, z);
            return c == null ? (byte)0 : c.Meta[(y * CHUNK + (z & 15)) * CHUNK + (x & 15)];
        }

        void SetBox(int i, double x1, double y1, double z1, double x2, double y2, double z2)
        {
            boxes[i, 0] = x1; boxes[i, 1] = y1; boxes[i, 2] = z1;
            boxes[i, 3] = x2; boxes[i, 4] = y2; boxes[i, 5] = z2;
        }

        bool FenceLink(int x, int y, int z)
        {
            byte b = GetBlock(x, y, z);
            return IsFence(b) || IsFull(b);
        }

        // Забор: столбик и перекладины к соседним заборам и целым блокам.
        // Для столкновений забор выше клетки на полблока, это добавляется в CellBoxes.
        int AddFence(int x, int y, int z, int n, double ymax, bool collision)
        {
            SetBox(n++, 0.375, 0, 0.375, 0.625, ymax, 0.625);
            bool pxl = FenceLink(x + 1, y, z), mxl = FenceLink(x - 1, y, z);
            bool pzl = FenceLink(x, y, z + 1), mzl = FenceLink(x, y, z - 1);

            if (collision)
            {
                if (pxl) SetBox(n++, 0.625, 0, 0.4375, 1, ymax, 0.5625);
                if (mxl) SetBox(n++, 0, 0, 0.4375, 0.375, ymax, 0.5625);
                if (pzl) SetBox(n++, 0.4375, 0, 0.625, 0.5625, ymax, 1);
                if (mzl) SetBox(n++, 0.4375, 0, 0, 0.5625, ymax, 0.375);
            }
            else
            {
                // две перекладины, верхняя и нижняя
                for (int k = 0; k < 2; k++)
                {
                    double lo = k == 0 ? 0.375 : 0.75, hi = lo + 0.1875;
                    if (pxl) SetBox(n++, 0.625, lo, 0.4375, 1, hi, 0.5625);
                    if (mxl) SetBox(n++, 0, lo, 0.4375, 0.375, hi, 0.5625);
                    if (pzl) SetBox(n++, 0.4375, lo, 0.625, 0.5625, hi, 1);
                    if (mzl) SetBox(n++, 0.4375, lo, 0, 0.5625, hi, 0.375);
                }
            }
            return n;
        }

        // Части блока в клетке (координаты внутри клетки 0..1). Возвращает их число, части лежат в массиве boxes.
        int BlockBoxes(int x, int y, int z, byte id, byte meta, bool collision)
        {
            if (id < SHAPED0) { SetBox(0, 0, 0, 0, 1, 1, 1); return 1; }

            switch ((id - SHAPED0) / 24)
            {
                case 0: // полублок: низ или верх
                    if ((meta & 1) != 0) SetBox(0, 0, 0.5, 0, 1, 1, 1); else SetBox(0, 0, 0, 0, 1, 0.5, 1);
                    return 1;
                case 1: // ступени: основание и ступенька со стороны, куда они поднимаются
                    {
                        int f = meta & 3;
                        bool flip = (meta & 4) != 0;
                        SetBox(0, 0, flip ? 0.5 : 0, 0, 1, flip ? 1 : 0.5, 1);
                        double s1 = flip ? 0 : 0.5, s2 = flip ? 0.5 : 1;
                        if (f == 0) SetBox(1, 0, s1, 0.5, 1, s2, 1);
                        else if (f == 1) SetBox(1, 0.5, s1, 0, 1, s2, 1);
                        else if (f == 2) SetBox(1, 0, s1, 0, 1, s2, 0.5);
                        else SetBox(1, 0, s1, 0, 0.5, s2, 1);
                        return 2;
                    }
                case 2:
                    return AddFence(x, y, z, 0, 1.0, collision);
                default: // люк: закрытый лежит плашмя, открытый стоит у стены, к которой прикреплён
                    {
                        const double t = 0.1875;
                        int f = meta & 3;
                        if ((meta & 4) == 0)
                        {
                            if ((meta & 8) != 0) SetBox(0, 0, 1 - t, 0, 1, 1, 1); else SetBox(0, 0, 0, 0, 1, t, 1);
                        }
                        else if (f == 0) SetBox(0, 0, 0, 1 - t, 1, 1, 1);
                        else if (f == 1) SetBox(0, 1 - t, 0, 0, 1, 1, 1);
                        else if (f == 2) SetBox(0, 0, 0, 0, 1, 1, t);
                        else SetBox(0, 0, 0, 0, t, 1, 1);
                        return 1;
                    }
            }
        }

        // Все части блоков в клетке. Для столкновений к ним добавляется верхняя половина забора из клетки снизу.
        int CellBoxes(int x, int y, int z, bool collision)
        {
            int n = 0;
            byte b = GetBlock(x, y, z);
            if (b != AIR) n = BlockBoxes(x, y, z, b, GetMeta(x, y, z), collision);
            if (collision && IsFence(GetBlock(x, y - 1, z))) n = AddFence(x, y - 1, z, n, 0.5, true);
            return n;
        }

        // Пересекается ли брусок (x1..x2, y1..y2, z1..z2) с чем-то твёрдым в клетке
        bool CellSolid(int bx, int by, int bz, double ax1, double ay1, double az1, double ax2, double ay2, double az2)
        {
            byte b = GetBlock(bx, by, bz);
            if (b != AIR && b < SHAPED0) return true;

            int n = CellBoxes(bx, by, bz, true);
            for (int i = 0; i < n; i++)
                if (ax1 < bx + boxes[i, 3] && ax2 > bx + boxes[i, 0] &&
                    ay1 < by + boxes[i, 4] && ay2 > by + boxes[i, 1] &&
                    az1 < bz + boxes[i, 5] && az2 > bz + boxes[i, 2])
                    return true;
            return false;
        }

        // Высота, на которую встанет тот, кто упёрся ногами в блок (учитывает полублоки и ступени)
        double FloorTop(double x, double ny, double z, double r)
        {
            int by = (int)Math.Floor(ny);
            double best = by;
            for (int bx = (int)Math.Floor(x - r); bx <= (int)Math.Floor(x + r); bx++)
                for (int bz = (int)Math.Floor(z - r); bz <= (int)Math.Floor(z + r); bz++)
                {
                    int n = CellBoxes(bx, by, bz, true);
                    for (int i = 0; i < n; i++)
                        if (x - r < bx + boxes[i, 3] && x + r > bx + boxes[i, 0] &&
                            z - r < bz + boxes[i, 5] && z + r > bz + boxes[i, 2] &&
                            by + boxes[i, 4] > ny)
                            best = Math.Max(best, by + boxes[i, 4]);
                }
            return best > by ? best : by + 1;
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
                double sx = 0.5 + (i - 1) * 3, sy = SurfaceY(sx, 5.5);
                if (GetBlock((int)Math.Floor(sx), (int)sy - 1, 5) != GRASS) continue; // там дерево
                var pig = new Pig { X = sx, Y = sy, Z = 5.5, Yaw = Math.PI };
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
                        if (CellSolid(bx, by, bz, x - 0.35, y, z - 0.35, x + 0.35, y + 0.9, z + 0.35)) return true;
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
                    pig.Y = FloorTop(pig.X, ny, pig.Z, 0.35);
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
                    if (b >= SHAPED0)
                    {
                        // блок неполной формы: проверяем попадание в его части, иначе луч летит дальше
                        int cnt = CellBoxes(x, y, z, false);
                        double bestT = double.MaxValue;
                        int bestAxis = -1;
                        for (int i = 0; i < cnt; i++)
                        {
                            double near = 0, far = 1e30;
                            int axis = -1;
                            if (!Slab(ox, dx, x + boxes[i, 0], x + boxes[i, 3], ref near, ref far, ref axis, 0)) continue;
                            if (!Slab(oy, dy, y + boxes[i, 1], y + boxes[i, 4], ref near, ref far, ref axis, 1)) continue;
                            if (!Slab(oz, dz, z + boxes[i, 2], z + boxes[i, 5], ref near, ref far, ref axis, 2)) continue;
                            if (axis >= 0 && near < bestT) { bestT = near; bestAxis = axis; }
                        }
                        if (bestAxis < 0) continue;
                        if (bestT > maxDist) return false;
                        dist = bestT;
                        nx = bestAxis == 0 ? (dx > 0 ? -1 : 1) : 0;
                        ny = bestAxis == 1 ? (dy > 0 ? -1 : 1) : 0;
                        nz = bestAxis == 2 ? (dz > 0 ? -1 : 1) : 0;
                    }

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
            if (hasTarget && !inventoryOpen) DrawOutline(target.X, target.Y, target.Z, target.Block);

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
                        int idx = (y * CHUNK + lz) * CHUNK + lx;
                        byte b = c.Data[idx];
                        if (b == AIR) continue;

                        int x = ox + lx, z = oz + lz;
                        if (b >= SHAPED0) { EmitShaped(x, y, z, b, c.Meta[idx]); continue; }

                        int top, side, bottom;
                        BlockTextures(b, out top, out side, out bottom);

                        // грань рисуем, если за ней пусто или неполный блок (полублок, забор и т.п.)
                        if (!IsFull(GetBlock(x, y + 1, z)))
                            Face(top, 1.0f, x, y + 1, z, x, y + 1, z + 1, x + 1, y + 1, z + 1, x + 1, y + 1, z);
                        if (y > 0 && !IsFull(GetBlock(x, y - 1, z)))
                            Face(bottom, 0.5f, x, y, z, x + 1, y, z, x + 1, y, z + 1, x, y, z + 1);
                        if (!IsFull(GetBlock(x + 1, y, z)))
                            Face(side, 0.75f, x + 1, y, z, x + 1, y + 1, z, x + 1, y + 1, z + 1, x + 1, y, z + 1);
                        if (!IsFull(GetBlock(x - 1, y, z)))
                            Face(side, 0.75f, x, y, z + 1, x, y + 1, z + 1, x, y + 1, z, x, y, z);
                        if (!IsFull(GetBlock(x, y, z + 1)))
                            Face(side, 0.62f, x + 1, y, z + 1, x + 1, y + 1, z + 1, x, y + 1, z + 1, x, y, z + 1);
                        if (!IsFull(GetBlock(x, y, z - 1)))
                            Face(side, 0.62f, x, y, z, x, y + 1, z, x + 1, y + 1, z, x + 1, y, z);
                    }
            GL.End();
            GL.EndList();
        }

        // Блок особой формы: рисуем каждую его часть, а грани, прижатые к целому соседу, пропускаем
        void EmitShaped(int x, int y, int z, byte id, byte meta)
        {
            int tex = MaterialTex((id - SHAPED0) % 24);
            int nf = 0;
            if (IsFull(GetBlock(x - 1, y, z))) nf |= 1;
            if (IsFull(GetBlock(x + 1, y, z))) nf |= 2;
            if (IsFull(GetBlock(x, y - 1, z))) nf |= 4;
            if (IsFull(GetBlock(x, y + 1, z))) nf |= 8;
            if (IsFull(GetBlock(x, y, z - 1))) nf |= 16;
            if (IsFull(GetBlock(x, y, z + 1))) nf |= 32;

            int n = BlockBoxes(x, y, z, id, meta, false);
            for (int i = 0; i < n; i++)
                Box(tex, x + boxes[i, 0], y + boxes[i, 1], z + boxes[i, 2],
                    x + boxes[i, 3], y + boxes[i, 4], z + boxes[i, 5], nf, x, y, z);
        }

        static void Vt(int tex, float x, float y, float z, float fu, float fv)
        {
            float u0 = (tex - 1) / 64f;
            GL.TexCoord2(u0 + 0.0002f + fu * (1f / 64f - 0.0004f), fv);
            GL.Vertex3(x, y, z);
        }

        // Параллелепипед с текстурой, вырезанной по размеру части. nf - какие соседи целые (1 -X, 2 +X, 4 -Y, 8 +Y, 16 -Z, 32 +Z)
        static void Box(int tex, double x1, double y1, double z1, double x2, double y2, double z2,
                        int nf, int cx, int cy, int cz)
        {
            const double e = 1e-6;
            float X1 = (float)x1, Y1 = (float)y1, Z1 = (float)z1, X2 = (float)x2, Y2 = (float)y2, Z2 = (float)z2;
            float u1 = (float)(x1 - cx), u2 = (float)(x2 - cx);
            float v1 = (float)(y1 - cy), v2 = (float)(y2 - cy);
            float w1 = (float)(z1 - cz), w2 = (float)(z2 - cz);

            if (!((nf & 8) != 0 && y2 >= cy + 1 - e))
            {
                GL.Color3(1f, 1f, 1f);
                Vt(tex, X1, Y2, Z1, u1, w1); Vt(tex, X1, Y2, Z2, u1, w2); Vt(tex, X2, Y2, Z2, u2, w2); Vt(tex, X2, Y2, Z1, u2, w1);
            }
            if (!((nf & 4) != 0 && y1 <= cy + e))
            {
                GL.Color3(0.5f, 0.5f, 0.5f);
                Vt(tex, X1, Y1, Z1, u1, w1); Vt(tex, X2, Y1, Z1, u2, w1); Vt(tex, X2, Y1, Z2, u2, w2); Vt(tex, X1, Y1, Z2, u1, w2);
            }
            if (!((nf & 2) != 0 && x2 >= cx + 1 - e))
            {
                GL.Color3(0.75f, 0.75f, 0.75f);
                Vt(tex, X2, Y1, Z1, w1, 1 - v1); Vt(tex, X2, Y2, Z1, w1, 1 - v2); Vt(tex, X2, Y2, Z2, w2, 1 - v2); Vt(tex, X2, Y1, Z2, w2, 1 - v1);
            }
            if (!((nf & 1) != 0 && x1 <= cx + e))
            {
                GL.Color3(0.75f, 0.75f, 0.75f);
                Vt(tex, X1, Y1, Z1, w1, 1 - v1); Vt(tex, X1, Y2, Z1, w1, 1 - v2); Vt(tex, X1, Y2, Z2, w2, 1 - v2); Vt(tex, X1, Y1, Z2, w2, 1 - v1);
            }
            if (!((nf & 32) != 0 && z2 >= cz + 1 - e))
            {
                GL.Color3(0.62f, 0.62f, 0.62f);
                Vt(tex, X1, Y1, Z2, u1, 1 - v1); Vt(tex, X1, Y2, Z2, u1, 1 - v2); Vt(tex, X2, Y2, Z2, u2, 1 - v2); Vt(tex, X2, Y1, Z2, u2, 1 - v1);
            }
            if (!((nf & 16) != 0 && z1 <= cz + e))
            {
                GL.Color3(0.62f, 0.62f, 0.62f);
                Vt(tex, X1, Y1, Z1, u1, 1 - v1); Vt(tex, X1, Y2, Z1, u1, 1 - v2); Vt(tex, X2, Y2, Z1, u2, 1 - v2); Vt(tex, X2, Y1, Z1, u2, 1 - v1);
            }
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
            float u0 = (tex - 1) / 64f + 0.0002f, u1 = tex / 64f - 0.0002f;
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

        void DrawOutline(int bx, int by, int bz, byte block)
        {
            GL.LineWidth(2f);
            GL.Color3(0f, 0f, 0f);
            GL.Begin(BeginMode.Lines);
            if (block >= SHAPED0)
            {
                int n = CellBoxes(bx, by, bz, false);
                for (int i = 0; i < n; i++)
                    OutlineBox(bx + boxes[i, 0], by + boxes[i, 1], bz + boxes[i, 2],
                               bx + boxes[i, 3], by + boxes[i, 4], bz + boxes[i, 5]);
            }
            else OutlineBox(bx, by, bz, bx + 1, by + 1, bz + 1);
            GL.End();
        }

        static void OutlineBox(double ax, double ay, double az, double bx, double by, double bz)
        {
            const float e = 0.004f;
            float x0 = (float)ax - e, y0 = (float)ay - e, z0 = (float)az - e;
            float x1 = (float)bx + e, y1 = (float)by + e, z1 = (float)bz + e;

            Line(x0, y0, z0, x1, y0, z0); Line(x1, y0, z0, x1, y0, z1);
            Line(x1, y0, z1, x0, y0, z1); Line(x0, y0, z1, x0, y0, z0);
            Line(x0, y1, z0, x1, y1, z0); Line(x1, y1, z0, x1, y1, z1);
            Line(x1, y1, z1, x0, y1, z1); Line(x0, y1, z1, x0, y1, z0);
            Line(x0, y0, z0, x0, y1, z0); Line(x1, y0, z0, x1, y1, z0);
            Line(x1, y0, z1, x1, y1, z1); Line(x0, y0, z1, x0, y1, z1);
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
                sig = sig * 31 + catalogScroll;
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
                  "1-9 или колесо - выбор, E - инвентарь, C - бревно в доски, R - в начало, F11 - весь экран, Esc - отпустить мышь\n" +
                  "ПКМ по люку - открыть, Shift+ПКМ - поставить блок рядом\n" +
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
            for (int w = 0; w < 8; w++)
            {
                AddItem(LogBlock(w), 16);
                AddItem(PlankBlock(w), 16);
            }

            for (int block = 1; block <= 45; block++)
            {
                if (block == 4) continue; // этот номер не занят
                int top, side, bottom;
                BlockTextures(block, out top, out side, out bottom);
                icons[block] = new[] { MakeFace(top, 1.0), MakeFace(side, 0.75), MakeFace(side, 0.55) };
            }
            // у полублоков, ступеней, заборов и люков те же цвета, что у доски или шерсти, из которой они сделаны
            for (int id = SHAPED0; id < SHAPED0 + 96; id++) icons[id] = icons[MaterialBase((id - SHAPED0) % 24)];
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
            return Math.Max(32, Math.Min(ClientSize.Width / 18, ClientSize.Height / 13));
        }

        // ---------- Каталог блоков ----------
        // В открытом инвентаре над рюкзаком лежат все виды блоков.
        // ЛКМ - взять стопку 64, ПКМ - взять один, клик с блоком в руке по каталогу - выбросить его.

        static readonly byte[] CatalogBlocks = BuildCatalog();
        bool drawCount = true;
        int catalogScroll; // на сколько рядов прокручен каталог

        static byte[] BuildCatalog()
        {
            var list = new List<byte> { GRASS, DIRT, STONE };
            for (int b = 6; b <= 45; b++) list.Add((byte)b);
            for (int b = SHAPED0; b < SHAPED0 + 96; b++) list.Add((byte)b); // полублоки, ступени, заборы, люки
            return list.ToArray();
        }

        int CatalogTop(int size)
        {
            double total = size * 9 + size / 3.0 + 72; // каталог 5 рядов, рюкзак 3, панель 1, две подписи
            return (int)((ClientSize.Height - total) / 2) + 36;
        }

        Rectangle CatalogRect(int i)
        {
            int size = SlotSize();
            int x = ClientSize.Width / 2 - size * 9 / 2 + (i % 9) * size;
            return new Rectangle(x, CatalogTop(size) + (i / 9) * size, size, size);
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
                int top = CatalogTop(size) + size * 5 + 36; // верх рюкзака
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
                var panel = Rectangle.FromLTRB(first.Left - 12, CatalogRect(0).Top - 36, last.Right + 12, last.Bottom + 12);
                using (var back = new SolidBrush(Color.FromArgb(235, 45, 52, 64)))
                    g.FillRectangle(back, panel);
                g.DrawRectangle(Pens.Black, panel);
                g.DrawString("Блоки: ЛКМ - стопка, ПКМ - один, колесо - прокрутка, клик с блоком в руке - выбросить", Font, Brushes.White, panel.Left + 10, panel.Top + 10);
                g.DrawString("Инвентарь", Font, Brushes.White, panel.Left + 10, first.Top - 26);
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

                if (inventoryOpen)
                {
                    var icon = new Slot { Count = 1 };
                    drawCount = false;
                    for (int i = 0; i < 45; i++)
                    {
                        int idx = catalogScroll * 9 + i;
                        if (idx >= CatalogBlocks.Length) break;
                        Rectangle r = CatalogRect(i);
                        g.FillRectangle(cell, r);
                        if (r.Contains(mouse)) g.FillRectangle(hover, r);
                        g.DrawRectangle(border, r);
                        icon.Block = CatalogBlocks[idx];
                        DrawStack(g, icon, r);
                    }
                    drawCount = true;
                }
            }

            if (inventoryOpen && held.Count > 0)
                DrawStack(g, held, new Rectangle(mouse.X - size / 2, mouse.Y - size / 2, size, size));

            string label = "";
            if (inventoryOpen)
            {
                for (int i = 0; i < 36; i++)
                    if (inventory[i].Count > 0 && SlotRect(i).Contains(mouse)) label = BlockName(inventory[i].Block);
                for (int i = 0; i < 45 && catalogScroll * 9 + i < CatalogBlocks.Length; i++)
                    if (CatalogRect(i).Contains(mouse)) label = BlockName(CatalogBlocks[catalogScroll * 9 + i]);
            }
            else if (inventory[hotbar].Count > 0) label = BlockName(inventory[hotbar].Block);

            if (label.Length > 0)
            {
                SizeF ts = g.MeasureString(label, Font);
                float lx = inventoryOpen ? mouse.X + 14 : ClientSize.Width / 2 - ts.Width / 2;
                float ly = inventoryOpen ? mouse.Y - ts.Height - 6 : SlotRect(0).Top - ts.Height - 8;
                g.DrawString(label, Font, Brushes.Black, lx + 1, ly + 1);
                g.DrawString(label, Font, Brushes.White, lx, ly);
            }
        }

        // Значок - кубик из трёх граней и количество в углу
        void DrawStack(Graphics g, Slot slot, Rectangle r)
        {
            if (slot.Count == 0) return;

            float s = r.Width * 0.7f;
            float x = r.X + (r.Width - s) / 2, y = r.Y + (r.Height - s) / 2;
            Bitmap[] faces = icons[slot.Block];

            DrawIcon(g, slot.Block, faces, x, y, s);

            if (!drawCount) return;

            string text = slot.Count.ToString();
            SizeF t = g.MeasureString(text, Font);
            g.DrawString(text, Font, Brushes.Black, r.Right - t.Width, r.Bottom - t.Height);
            g.DrawString(text, Font, Brushes.White, r.Right - t.Width - 1, r.Bottom - t.Height - 1);
        }

        // Значок блока - кубик; у блоков особой формы рисуем их профиль
        static PointF Iso(float x0, float y0, float s, double a, double b, double h)
        {
            return new PointF(x0 + (float)(a + b) * s / 2, y0 + s / 4 + (float)(a - b) * s / 4 + (float)(1 - h) * s / 2);
        }

        static void DrawIsoBox(Graphics g, Bitmap[] faces, float x0, float y0, float s,
                               double a1, double a2, double b1, double b2, double h1, double h2)
        {
            g.DrawImage(faces[0], new[] { Iso(x0, y0, s, a1, b1, h2), Iso(x0, y0, s, a1, b2, h2), Iso(x0, y0, s, a2, b1, h2) });
            g.DrawImage(faces[1], new[] { Iso(x0, y0, s, a1, b1, h2), Iso(x0, y0, s, a2, b1, h2), Iso(x0, y0, s, a1, b1, h1) });
            g.DrawImage(faces[2], new[] { Iso(x0, y0, s, a2, b1, h2), Iso(x0, y0, s, a2, b2, h2), Iso(x0, y0, s, a2, b1, h1) });
        }

        static void DrawIcon(Graphics g, byte block, Bitmap[] faces, float x, float y, float s)
        {
            if (block < SHAPED0)
            {
                DrawIsoBox(g, faces, x, y, s, 0, 1, 0, 1, 0, 1);
                return;
            }

            switch ((block - SHAPED0) / 24)
            {
                case 0: // полублок
                    DrawIsoBox(g, faces, x, y, s, 0, 1, 0, 1, 0, 0.5);
                    break;
                case 1: // ступени
                    DrawIsoBox(g, faces, x, y, s, 0, 1, 0, 1, 0, 0.5);
                    DrawIsoBox(g, faces, x, y, s, 0, 0.5, 0, 1, 0.5, 1);
                    break;
                case 2: // забор: перекладины и столбик
                    DrawIsoBox(g, faces, x, y, s, 0, 0.375, 0.4375, 0.5625, 0.375, 0.5625);
                    DrawIsoBox(g, faces, x, y, s, 0, 0.375, 0.4375, 0.5625, 0.75, 0.9375);
                    DrawIsoBox(g, faces, x, y, s, 0.375, 0.625, 0.375, 0.625, 0, 1);
                    DrawIsoBox(g, faces, x, y, s, 0.625, 1, 0.4375, 0.5625, 0.375, 0.5625);
                    DrawIsoBox(g, faces, x, y, s, 0.625, 1, 0.4375, 0.5625, 0.75, 0.9375);
                    break;
                default: // люк
                    DrawIsoBox(g, faces, x, y, s, 0, 1, 0, 1, 0, 0.1875);
                    break;
            }
        }

        void ClickInventory(MouseButtons button)
        {
            if (button != MouseButtons.Left && button != MouseButtons.Right) return;

            for (int i = 0; i < 45 && catalogScroll * 9 + i < CatalogBlocks.Length; i++)
            {
                if (!CatalogRect(i).Contains(mouse)) continue;
                if (held.Count > 0) held.Count = 0; // блок в руке выбрасываем
                else
                {
                    held.Block = CatalogBlocks[catalogScroll * 9 + i];
                    held.Count = button == MouseButtons.Left ? MAX_STACK : 1;
                }
                return;
            }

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
            // ищем ближайшее место, где над землёй нет дерева
            bool found = false;
            for (int r = 0; r <= 10 && !found; r++)
                for (int dx = -r; dx <= r && !found; dx++)
                    for (int dz = -r; dz <= r && !found; dz++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r) continue;
                        double sx = 0.5 + dx, sz = 0.5 + dz;
                        double sy = SurfaceY(sx, sz);
                        if (GetBlock((int)Math.Floor(sx), (int)sy - 1, (int)Math.Floor(sz)) == GRASS)
                        {
                            px = sx;
                            pz = sz;
                            found = true;
                        }
                    }
            py = SurfaceY(px, pz);
            while (Collides(px, py, pz)) py++; // если в начале что-то построено, встаём сверху
        }

        // Пересекается ли тело игрока с блоком
        bool Collides(double x, double y, double z)
        {
            for (int bx = (int)Math.Floor(x - 0.3); bx <= (int)Math.Floor(x + 0.3); bx++)
                for (int by = (int)Math.Floor(y); by <= (int)Math.Floor(y + 1.8); by++)
                    for (int bz = (int)Math.Floor(z - 0.3); bz <= (int)Math.Floor(z + 0.3); bz++)
                        if (CellSolid(bx, by, bz, x - 0.3, y, z - 0.3, x + 0.3, y + 1.8, z + 0.3)) return true;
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
                // препятствие не выше полублока - просто поднимаемся на него
                if (!Collides(px + mx, py, pz)) px += mx;
                else if (onGround && !Collides(px + mx, py + 0.55, pz)) { px += mx; py += 0.55; }
                if (!Collides(px, py, pz + mz)) pz += mz;
                else if (onGround && !Collides(px, py + 0.55, pz + mz)) { pz += mz; py += 0.55; }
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
                    py = FloorTop(px, ny, pz, 0.3); // встали на блок (или на полублок)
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
                // люк открывается и закрывается правой кнопкой, а с Shift рядом с ним ставится блок
                if (IsTrapdoor(h.Block) && (ModifierKeys & Keys.Shift) == 0)
                {
                    SetBlock(h.X, h.Y, h.Z, h.Block, (byte)(GetMeta(h.X, h.Y, h.Z) ^ 4));
                    return;
                }

                Slot slot = inventory[hotbar];
                if (slot.Count == 0) return;

                // на какой высоте клетки ткнули: выше середины - ступени и полублок встанут вверх ногами
                double hitY = py + 1.62 + dy * h.Dist - h.Y;

                // два полублока одного вида, положенные друг на друга, складываются в целый блок
                if (IsSlab(slot.Block) && h.Block == slot.Block)
                {
                    bool topHalf = (GetMeta(h.X, h.Y, h.Z) & 1) != 0;
                    if ((h.NY > 0 && !topHalf) || (h.NY < 0 && topHalf))
                    {
                        SetBlock(h.X, h.Y, h.Z, MaterialBase((slot.Block - SHAPED0) % 24), 0);
                        slot.Count--;
                        return;
                    }
                }

                int x = h.X + h.NX, y = h.Y + h.NY, z = h.Z + h.NZ;
                if (y < 0 || y >= WY || GetChunk(x, z) == null || GetBlock(x, y, z) != AIR) return;

                byte meta = 0;
                if (slot.Block >= SHAPED0)
                {
                    int shape = (slot.Block - SHAPED0) / 24;
                    bool upper = h.NY < 0 || (h.NY == 0 && hitY > 0.5);
                    int facing = FacingFromYaw();
                    if (shape == 0) meta = (byte)(upper ? 1 : 0);
                    else if (shape == 1) meta = (byte)(facing | (upper ? 4 : 0));
                    else if (shape == 3)
                    {
                        // люк крепится к стене, на которую нажали; на пол и потолок - по взгляду игрока
                        int wall = h.NY == 0 ? DirIndex(-h.NX, -h.NZ) : facing;
                        meta = (byte)(wall | (upper ? 8 : 0));
                    }
                }

                SetBlock(x, y, z, slot.Block, meta);
                // не ставим блок в себя и в свинью
                if (Collides(px, py, pz) || pigs.Exists(q => PigCollides(q.X, q.Y, q.Z))) SetBlock(x, y, z, AIR, 0);
                else slot.Count--;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            mouse = e.Location;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (inventoryOpen)
            {
                int maxScroll = Math.Max(0, (CatalogBlocks.Length + 8) / 9 - 5);
                catalogScroll = Math.Max(0, Math.Min(maxScroll, catalogScroll + (e.Delta > 0 ? -1 : 1)));
                return;
            }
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
            if (e.KeyCode == Keys.C && firstPress) SawLog();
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
