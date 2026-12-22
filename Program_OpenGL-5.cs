    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.Drawing.Drawing2D;
    using System.Drawing.Text;
    using System.IO;
    using System.IO.Compression;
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
            const int GRID = 32;                    // УВЕЛИЧИЛИ с 16 до 32, чтобы помещалось до 8-10 чанков радиуса!

            // Настройки и состояние меню
            bool menuOpen;
            double fov = 75.0;          // 50..110 (угол обзора)
            double mouseSens = 0.003;   // 0.001..0.008 (чувствительность мыши)
            int renderRadius = 6;       // 2..8 (дальность прорисовки в чанках)
            bool vsyncEnabled = true;   // вертикальная синхронизация
            int draggingSlider = -1;    // какой ползунок сейчас тянем (-1 = никакой, 0 = FOV, 1 = мышь, 2 = дальность)
                                        // таблица чанков (степень двойки, больше 2*RADIUS+3)

            double fps, fpsTimer;
            int fpsShown;

            // Типы блоков
            const ushort AIR = 0, GRASS = 1, DIRT = 2, BEDROCK = 3, STONE = 5;
            // новые блоки природы и стройматериалы (номера 152..169)
            const ushort SAND = 152, GRAVEL = 153, SNOW = 154, ICE = 155, CLAY = 156, CACTUS = 157,
                       TALLGRASS = 158, FLOWER0 = 159, // цветы: 159..164 (шесть цветов)
                       WATER = 165, LAVA = 166, GLASS = 167, BRICK = 168, SANDBRICK = 169;
            // 16 кроватей (170..185; старая красная 151 тоже работает), терракота (186..201), цветное стекло (202..217),
            // сундук 218, блоки материалов 219..224 и руды 225..230 (уголь, железо, золото, изумруд, алмаз, тёмный сплав)
            const ushort BED0 = 170, TERRA0 = 186, STAINED0 = 202, CHEST = 218, BLOCK0 = 219, ORE0 = 225;
            // камень и кварц: 231..244
            const ushort SMOOTH_STONE = 231, POLISHED = 232, MOSSY = 233, CRACKED = 234, DIORITE = 235, GRANITE = 236,
                         ANDESITE = 237, BASALT = 238, QUARTZ = 239, QUARTZ_ORE = 240, QUARTZ_CHISELED = 241,
                         QUARTZ_PILLAR = 242, QUARTZ_BRICKS = 243, QUARTZ_SMOOTH = 244;
            const ushort FARMLAND = 245, PATH = 246; // грядка (мотыга) и тропинка (лопата)
            const int LAST_BLOCK = 246;
            // инструменты: 400 + вид * 6 + материал. Это предметы, в мире они не ставятся.
            const int TOOL0 = 400;
            const ushort IRON_ITEM = 430, GOLD_ITEM = 431; // ресурсы из генераторов
            // полублоки, ступени и стены из камня: 256 + форма * 32 + материал (форма: 0 полублок, 1 ступени, 2 стена)
            const int STONE0 = 256, STONE_MATS = 17;
            const int SEA_LEVEL = 25;       // уровень воды в озёрах
            const int SHAPED0 = 46; // с этого номера идут блоки особой формы: полублоки, ступени, заборы, люки

            readonly int[][] textures = new int[200][];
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
                public ushort Block;
                public int Count;
            }
            const int MAX_STACK = 64;
            readonly Slot[] inventory = new Slot[36];
            readonly Slot held = new Slot(); // стопка, которую держим мышью
            readonly Bitmap[][] icons = new Bitmap[500][]; // грани значков: верх, лево, право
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
                GenerateExtraTextures();
                GenerateNatureTextures();

                LoadTexture(1, "grass_block_top.png", true);
                LoadTexture(2, "dirt.png", false);
                LoadTexture(3, "bedrock.png", false);
                LoadTexture(4, "grass_block_side.png", false);
                InitInventory();          // ячейки и значки; мир создаётся после выбора в меню
                RefreshWorlds();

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
                glc.MouseUp += (s, e) => OnMouseUp(e);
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
            glc.VSync = vsyncEnabled;
            GL.ClearColor(0.55f, 0.78f, 1f, 1f);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthFunc(DepthFunction.Lequal);

                GL.Fog(FogParameter.FogMode, (int)FogMode.Linear);
                GL.Fog(FogParameter.FogStart, 50f);
                GL.Fog(FogParameter.FogEnd, 88f);
                GL.Fog(FogParameter.FogColor, new float[] { 0.55f, 0.78f, 1f, 1f });

                // Атлас: четыре текстуры 16x16 в одной полосе 64x16
                byte[] data = new byte[4096 * 16 * 4]; // было 1024
                for (int t = 1; t < textures.Length; t++) // было t <= 53
                {
                    if (textures[t] == null) continue;
                    for (int y = 0; y < 16; y++)
                        for (int x = 0; x < 16; x++)
                        {
                            int c = textures[t][y * 16 + x];
                            int o = (y * 4096 + (t - 1) * 16 + x) * 4; // было 1024
                            bool clear = c == -1; // -1 - прозрачный пиксель (трава, цветы, стекло)
                            data[o] = clear ? (byte)0 : (byte)((c >> 16) & 255);
                            data[o + 1] = clear ? (byte)0 : (byte)((c >> 8) & 255);
                            data[o + 2] = clear ? (byte)0 : (byte)(c & 255);
                            data[o + 3] = clear ? (byte)0 : (byte)255;
                        }
                }
                atlasTex = GL.GenTexture();
                GL.BindTexture(TextureTarget.Texture2D, atlasTex);
                GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba, 4096, 16, 0, // было 1024
                    OpenTK.Graphics.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, data);
                NearestClamp();

                // Текстура для интерфейса создастся при первой отрисовке
                hudTex = GL.GenTexture();
                if (hudG != null) { hudG.Dispose(); hudG = null; }
                if (hudBmp != null) { hudBmp.Dispose(); hudBmp = null; }

                // после пересоздания окна списки команд видеокарты потеряны - строим заново
                foreach (Chunk c in loaded) { c.List = 0; c.List2 = 0; c.Dirty = true; }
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
                public ushort[] Data = new ushort[CHUNK * WY * CHUNK];
                public byte[] Meta = new byte[CHUNK * WY * CHUNK]; // положение блока: сторона, перевёрнут, открыт
                public int MaxY;          // самый высокий непустой блок
                public bool Modified;     // игрок менял блоки
                public bool Dirty = true; // нужно пересобрать картинку (OpenGL)
                public bool Urgent;       // и сделать это сразу, например после ломания блока
                public int List;          // список команд OpenGL
                public int List2;         // второй список: полупрозрачное (вода, лёд)
            }

            readonly Chunk[,] grid = new Chunk[GRID, GRID];
            readonly List<Chunk> loaded = new List<Chunk>(); // от ближних к дальним
            readonly Dictionary<long, Chunk> savedChunks = new Dictionary<long, Chunk>();
            readonly List<int> deadLists = new List<int>();
            int seed = 1;
            int camLiquid;      // 1 - камера в воде, 2 - в лаве
            readonly Dictionary<string, Slot[]> chests = new Dictionary<string, Slot[]>(); // содержимое сундуков по координатам
            Slot[] openChest;   // открытый сейчас сундук (27 ячеек)
            bool rayLiquids;    // луч попадает и в жидкость (Shift + ЛКМ убирает воду и лаву)
            double lavaTime;    // сколько игрок уже стоит в лаве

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

            void SetBlock(int x, int y, int z, ushort b)
            {
                SetBlock(x, y, z, b, 0);
            }

            void SetBlock(int x, int y, int z, ushort b, byte meta)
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
                    { ushort sb = GetBlock(ix, y, iz); if (sb != AIR && !IsPlant(sb)) return y + 1; }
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

                if (worldType != 0) { FillSimpleChunk(c); return c; }

                for (int lz = 0; lz < CHUNK; lz++)
                    for (int lx = 0; lx < CHUNK; lx++)
                    {
                        int wx = cx * CHUNK + lx, wz = cz * CHUNK + lz;
                        int h = TerrainHeight(wx, wz);
                        int biome = Biome(wx, wz);
                        ushort topB, subB;
                        ColumnBlocks(wx, wz, h, biome, out topB, out subB);
                        int topY = h;
                        for (int y = 0; y <= h; y++)
                        {
                            ushort b;
                            if (y == 0) b = BEDROCK;       // дно мира
                            else if (y == h) b = topB;     // верхний слой: трава, песок, снег...
                            else if (y >= h - 3) b = subB; // 3 слоя под ним
                            else b = STONE;                // ниже камень
                            c.Data[(y * CHUNK + lz) * CHUNK + lx] = b;
                        }
                        // пласты диорита, гранита, андезита и базальта внутри камня
                        for (int y = 1; y <= h - 4; y++)
                        {
                            int si = (y * CHUNK + lz) * CHUNK + lx;
                            if (c.Data[si] != STONE) continue;
                            double vein = ValueNoise((wx + y * 3) / 9.0, (wz - y * 2) / 9.0, seed + 600 + y / 7);
                            if (vein > 0.76) c.Data[si] = y < 9 ? BASALT : (y / 7 % 3 == 0 ? DIORITE : y / 7 % 3 == 1 ? GRANITE : ANDESITE);
                        }

                        // руды в камне: одиночные и парные вкрапления
                        for (int y = 2; y <= h - 5; y++)
                        {
                            int oi = (y * CHUNK + lz) * CHUNK + lx;
                            if (c.Data[oi] != STONE) continue;
                            int rr = (Hash(wx + y * 7919, wz - y * 104729, seed + 500) & 0x7FFFFFFF) % 1000;
                            ushort ore = AIR;
                            if (rr < 12) ore = ORE0;                                   // уголь
                            else if (rr < 18) ore = (ushort)(ORE0 + 1);                  // железо
                            else if (rr < 22) { if (y < 18) ore = (ushort)(ORE0 + 2); }  // золото глубже
                            else if (rr < 24) { if (y < 12) ore = (ushort)(ORE0 + 4); }  // алмаз ещё глубже
                            else if (rr == 24) { if (h >= 40 && y >= 16) ore = (ushort)(ORE0 + 3); } // изумруд только в горах
                            else if (rr == 25) { if (y <= 8) ore = (ushort)(ORE0 + 5); }  // тёмный сплав у самого дна
                            if (rr >= 26 && rr < 30 && y < 30) ore = QUARTZ_ORE;          // кварц
                            if (ore == AIR) continue;
                            c.Data[oi] = ore;
                            if (lx < CHUNK - 1 && ((rr >> 1) & 1) == 1 && c.Data[oi + 1] == STONE) c.Data[oi + 1] = ore;
                        }
                        if (h < SEA_LEVEL)
                        {
                            // озеро; в холодном краю вода сверху замёрзшая
                            for (int y = h + 1; y <= SEA_LEVEL; y++)
                                c.Data[(y * CHUNK + lz) * CHUNK + lx] = (y == SEA_LEVEL && biome == 2) ? ICE : WATER;
                            topY = SEA_LEVEL;
                        }
                        else if (topB == GRASS)
                        {
                            // трава и цветы; цветы собираются полянами
                            int r = Hash(wx, wz, seed + 61) & 0xFFFF;
                            double meadow = ValueNoise(wx / 9.0, wz / 9.0, seed + 71);
                            ushort plant = AIR;
                            if (meadow > 0.62 && r % 4 == 1)
                                plant = (ushort)(FLOWER0 + Math.Min(5, (int)((meadow - 0.62) / 0.38 * 6)));
                            else if (r % 130 == 7)
                                plant = (ushort)(FLOWER0 + ((Hash(wx, wz, seed + 67) >> 5) & 7) % 6);
                            else if (r % 8 == 0)
                                plant = TALLGRASS;
                            if (plant != AIR && h + 1 < WY)
                            {
                                c.Data[((h + 1) * CHUNK + lz) * CHUNK + lx] = plant;
                                topY = h + 1;
                            }
                        }
                        else if (topB == SAND && biome == 1 && h > SEA_LEVEL + 1 &&
                                 CactusSpot(wx, wz) && !CactusSpot(wx + 1, wz) && !CactusSpot(wx - 1, wz) &&
                                 !CactusSpot(wx, wz + 1) && !CactusSpot(wx, wz - 1))
                        {
                            int ch = 1 + ((Hash(wx, wz, seed + 89) >> 3) & 3) % 3; // кактус высотой 1..3
                            for (int y = h + 1; y <= h + ch && y < WY; y++)
                            {
                                c.Data[(y * CHUNK + lz) * CHUNK + lx] = CACTUS;
                                topY = y;
                            }
                        }
                        if (topY > c.MaxY) c.MaxY = topY;
                    }
                // деревья: смотрим и клетки за краем чанка, потому что крона соседнего дерева может заходить к нам
                for (int tz = cz * CHUNK - TREE_MARGIN; tz < cz * CHUNK + CHUNK + TREE_MARGIN; tz++)
                    for (int tx = cx * CHUNK - TREE_MARGIN; tx < cx * CHUNK + CHUNK + TREE_MARGIN; tx++)
                        if (IsTreeRoot(tx, tz)) PlaceTree(c, tx, tz);
                return c;
            }

            // ---------- Края и поверхность ----------

            // 0 - обычный край, 1 - жаркий (песок и кактусы), 2 - холодный (снег и лёд)
            int Biome(int x, int z)
            {
                if (ValueNoise(x / 150.0, z / 150.0, seed + 41) > 0.68) return 1;
                if (ValueNoise(x / 130.0, z / 130.0, seed + 31) > 0.68) return 2;
                return 0;
            }

            bool CactusSpot(int x, int z)
            {
                return (Hash(x, z, seed + 83) & 0xFFFF) % 60 == 0;
            }

            // Чем покрыт столбец: верхний слой и три слоя под ним
            void ColumnBlocks(int x, int z, int h, int biome, out ushort top, out ushort sub)
            {
                top = GRASS; sub = DIRT;
                if (biome == 1 || h <= SEA_LEVEL + 1) { top = SAND; sub = SAND; }              // пустыня и пляжи
                else if (biome == 2 || h >= 44 || (h >= 41 && ValueNoise(x / 5.0, z / 5.0, seed + 27) > 0.55))
                    top = SNOW;                                                                   // холод и вершины гор
                else if (h >= 36 && ValueNoise(x / 6.0, z / 6.0, seed + 29) > 0.74) { top = GRAVEL; sub = GRAVEL; }
                if (h < SEA_LEVEL)
                {
                    double p = ValueNoise(x / 7.0, z / 7.0, seed + 23);                           // дно озёр
                    if (p > 0.64) { top = CLAY; sub = CLAY; }
                    else if (p < 0.3) { top = GRAVEL; sub = GRAVEL; }
                }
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

            static ushort LogBlock(int w) { return (ushort)(6 + w * 3); }
            static ushort PlankBlock(int w) { return (ushort)(7 + w * 3); }
            static ushort LeafBlock(int w) { return (ushort)(8 + w * 3); }
            static bool IsLog(ushort b) { return b >= 6 && b <= 29 && (b - 6) % 3 == 0; }
            static bool IsLeaf(ushort b) { return b >= 6 && b <= 29 && (b - 6) % 3 == 2; }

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
                else if (b >= 142 && b <= 150) { top = side = bottom = b - 88; }
                else if (b == 151) { top = 63; side = 64; bottom = 64; }
                else if (b >= SAND && b <= CLAY) { top = side = bottom = b - 87; }          // 65..69
                else if (b == CACTUS) { top = 71; side = 70; bottom = 71; }
                else if (b >= TALLGRASS && b <= SANDBRICK) { top = side = bottom = b - 86; } // 72..83
                else if (b >= BED0 && b < BED0 + 16) { top = side = 38 + (b - BED0); bottom = 8; } // кровати: цвет одеяла
                else if (b >= TERRA0 && b < CHEST) { top = side = bottom = b - 102; }   // терракота и цветное стекло 84..115
                else if (b == CHEST) { top = 116; side = 117; bottom = 116; }
                else if (b >= BLOCK0 && b <= ORE0 + 5) { top = side = bottom = b - 100; } // блоки и руды 119..130
                else if (b == FARMLAND) { top = 148; side = bottom = 2; }
                else if (b == PATH) { top = 149; side = bottom = 2; }
                else if (b >= STONE0) { top = side = bottom = ShapedTex((ushort)b); }
                else if (b == BASALT) { top = bottom = 145; side = 138; }
                else if (b == QUARTZ_PILLAR) { top = bottom = 146; side = 142; }
                else if (b == QUARTZ_CHISELED) { top = bottom = 147; side = 141; }
                else if (b >= SMOOTH_STONE && b <= QUARTZ_SMOOTH) { top = side = bottom = b - 100; } // 131..144
                else if (b >= SHAPED0 && b < 142) { top = side = bottom = MaterialTex((b - SHAPED0) % 24); }
                else if (b == GRASS) { top = 1; side = 4; bottom = 2; }
                else { top = side = bottom = b; }
            }

            static readonly string[] BlockNames2 = { "Угольный блок", "Железный блок", "Золотой блок", "Изумрудный блок", "Алмазный блок", "Блок тёмного сплава" };
            static readonly string[] OreNames = { "уголь", "железо", "золото", "изумруд", "алмаз", "тёмный сплав" };

            static string BlockName(ushort b)
            {
                if (b == IRON_ITEM) return "Железный слиток";
                if (b == GOLD_ITEM) return "Золотой слиток";
                if (IsTool(b)) return ToolMaterials[ToolMaterial(b)] + " " + ToolNames[ToolType(b)];
                switch (b)
                {
                    case GRASS: return "Трава";
                    case DIRT: return "Земля";
                    case BEDROCK: return "Бедрок";
                    case STONE: return "Камень";
                    case 142: return "Булыжник";
                    case 143: return "Эндерняк";
                    case 144: return "Обсидиан";
                    case 145: return "Каменные кирпичи";
                    case 146: return "Песчаник";
                    case 147: return "Красная терракота";
                    case 148: return "Синяя терракота";
                    case 149: return "Жёлтая терракота";
                    case 150: return "Зелёная терракота";
                    case 151: return "Кровать: красная";
                    case CHEST: return "Сундук";
                    case FARMLAND: return "Грядка";
                    case PATH: return "Тропинка";
                    case SMOOTH_STONE: return "Гладкий камень";
                    case POLISHED: return "Полированный камень";
                    case MOSSY: return "Мшистые кирпичи";
                    case CRACKED: return "Треснутые кирпичи";
                    case DIORITE: return "Диорит";
                    case GRANITE: return "Гранит";
                    case ANDESITE: return "Андезит";
                    case BASALT: return "Базальт";
                    case QUARTZ: return "Кварцевый блок";
                    case QUARTZ_ORE: return "Руда: кварц";
                    case QUARTZ_CHISELED: return "Резной кварц";
                    case QUARTZ_PILLAR: return "Кварцевая колонна";
                    case QUARTZ_BRICKS: return "Кварцевые кирпичи";
                    case QUARTZ_SMOOTH: return "Гладкий кварц";
                    case SAND: return "Песок";
                    case GRAVEL: return "Гравий";
                    case SNOW: return "Снег";
                    case ICE: return "Лёд";
                    case CLAY: return "Глина";
                    case CACTUS: return "Кактус";
                    case TALLGRASS: return "Высокая трава";
                    case 159: return "Цветок красный";
                    case 160: return "Цветок жёлтый";
                    case 161: return "Цветок синий";
                    case 162: return "Цветок белый";
                    case 163: return "Цветок розовый";
                    case 164: return "Цветок фиолетовый";
                    case WATER: return "Вода";
                    case LAVA: return "Лава";
                    case GLASS: return "Стекло";
                    case BRICK: return "Кирпичи";
                    case SANDBRICK: return "Песчаные кирпичи";

                }
                if (IsBed(b)) return "Кровать: " + ClothNames[BedColor(b)];
                if (b >= TERRA0 && b < STAINED0) return "Терракота: " + ClothNames[b - TERRA0];
                if (IsStained(b)) return "Стекло: " + ClothNames[b - STAINED0];
                if (b >= BLOCK0 && b <= BLOCK0 + 5) return BlockNames2[b - BLOCK0];
                if (b >= ORE0 && b <= ORE0 + 5) return "Руда: " + OreNames[b - ORE0];
                if (b >= 6 && b <= 29)
                {
                    int part = (b - 6) % 3;
                    return WoodNames[(b - 6) / 3] + ": " + (part == 0 ? "бревно" : part == 1 ? "доски" : "листва");
                }
                if (b >= STONE0 && b < STONE0 + 96)
                {
                    string[] stoneShapes = { "полублок", "ступени", "стена" };
                    return BlockName(StoneBase[(b - STONE0) % 32]) + ": " + stoneShapes[(b - STONE0) / 32];
                }
                if (b >= SHAPED0 && b < 142)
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
            void GenerateExtraTextures()
            {
                for (int t = 54; t <= 64; t++) textures[t] = new int[16 * 16];

                // 54: Булыжник (0 - глубокий шов, 1 - тень камня, 2 - база, 3 - светлый скол, 4 - блик)
                int[] cobblePal = { Rgb(62, 62, 62), Rgb(94, 94, 94), Rgb(126, 126, 126), Rgb(154, 154, 154), Rgb(182, 182, 182) };
                string[] cobbleMap =
                {
                    "0344321034322100",
                    "3222221022222103",
                    "2221210022122102",
                    "1211003431110032",
                    "0000343222003431",
                    "3430222212032221",
                    "2221021221022120",
                    "2110343100343100",
                    "1003432210222210",
                    "0032222110212210",
                    "3422121003421100",
                    "2221100343220034",
                    "2110034322100322",
                    "1003422221003221",
                    "0032221210342210",
                    "0322110000221100"
                };
                FillPattern(54, cobbleMap, cobblePal);

                // 55: Эндерняк (пористый бледно-жёлтый камень с оливковыми впадинами)
                int[] endPal = { Rgb(158, 168, 108), Rgb(186, 194, 132), Rgb(214, 218, 156), Rgb(232, 236, 178), Rgb(246, 248, 204) };
                string[] endMap =
                {
                    "3432123432123321",
                    "4321012343212343",
                    "2210123322101234",
                    "1122343211012332",
                    "2343221101234321",
                    "3432100123432210",
                    "2210123432210123",
                    "1012343210123432",
                    "2343210012343211",
                    "3221012343210123",
                    "2101234321012343",
                    "1234321012343221",
                    "3432101234321012",
                    "2210123432101234",
                    "1012332101234322",
                    "2343210123321012"
                };
                FillPattern(55, endMap, endPal);

                // 56: Обсидиан (глубокий чёрно-фиолетовый с диагональными кристаллами)
                int[] obsPal = { Rgb(8, 6, 14), Rgb(19, 14, 31), Rgb(37, 25, 62), Rgb(62, 40, 102), Rgb(94, 62, 142) };
                string[] obsMap =
                {
                    "1101232101123210",
                    "1012343210123211",
                    "0123221101232101",
                    "1232100123432100",
                    "2210012343210012",
                    "1001234321001234",
                    "0123221001232112",
                    "1232100123210011",
                    "2100123432101232",
                    "0012343210123432",
                    "1232210012322101",
                    "2321001232100123",
                    "1100123210012343",
                    "0123432101232210",
                    "1234321012321001",
                    "2321001122100121"
                };
                FillPattern(56, obsMap, obsPal);

                // 57: Каменные кирпичи (перевязка 2 ряда, светлая верхняя фаска и тёмный раствор)
                int[] brickPal = { Rgb(68, 68, 70), Rgb(96, 96, 98), Rgb(122, 122, 124), Rgb(134, 134, 136), Rgb(156, 156, 158) };
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int row = y / 8;
                        int ly = y % 8;
                        int lx = (x + row * 8) % 16;
                        int c;
                        if (ly == 7 || lx == 15) c = brickPal[0];
                        else if (ly == 0 || lx == 0) c = brickPal[4];
                        else if (ly == 6 || lx == 14) c = brickPal[1];
                        else
                        {
                            int h = Math.Abs(Hash(x + row * 19, y, 57));
                            c = (h % 9 == 0) ? brickPal[1] : (h % 5 == 0) ? brickPal[2] : brickPal[3];
                        }
                        textures[57][y * 16 + x] = c;
                    }

                // 58: Песчаник (гладкая верхняя кромка, полосатый рельеф посередине и зернистый низ)
                int[] sandPal = { Rgb(178, 156, 108), Rgb(204, 186, 136), Rgb(219, 207, 163), Rgb(232, 222, 180), Rgb(242, 234, 198) };
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int h = Math.Abs(Hash(x, y, 58));
                        int c;
                        if (y == 0) c = (h % 4 == 0) ? sandPal[3] : sandPal[4];
                        else if (y == 1) c = (h % 3 == 0) ? sandPal[2] : sandPal[3];
                        else if (y == 2) c = sandPal[1];
                        else if (y >= 3 && y <= 5) c = ((x + y * 2) % 4 == 0) ? sandPal[1] : sandPal[2];
                        else if (y == 6) c = (h % 3 == 0) ? sandPal[0] : sandPal[1];
                        else c = (h % 7 == 0) ? sandPal[1] : (h % 4 == 0) ? sandPal[3] : sandPal[2];
                        textures[58][y * 16 + x] = c;
                    }

                // 59-62: Терракота (плотная обожжённая глина с мягкими мазками, как в Minecraft)
                int[] terraBase = { Rgb(143, 61, 47), Rgb(74, 60, 91), Rgb(186, 133, 35), Rgb(76, 83, 42) };
                for (int m = 0; m < 4; m++)
                    for (int y = 0; y < 16; y++)
                        for (int x = 0; x < 16; x++)
                        {
                            int h = Math.Abs(Hash(x / 2, y, 59 + m));
                            double k = (h % 5 == 0) ? 0.92 : (h % 5 == 1) ? 0.96 : (h % 5 == 4) ? 1.05 : 1.0;
                            if ((Math.Abs(Hash(x, y, 90 + m)) & 7) == 0) k *= 0.95;
                            textures[59 + m][y * 16 + x] = Shade(terraBase[m], k);
                        }

                // 63: Кровать верх (белая подушка, белый отворот простыни и красное одеяло с тенями)
                int[] bedTopPal =
                {
                    Rgb(128, 22, 22),   // 0: тёмная складка одеяла
                    Rgb(176, 36, 34),   // 1: базовое красное одеяло
                    Rgb(210, 52, 46),   // 2: светлая часть одеяла
                    Rgb(176, 180, 186), // 3: тень на белом
                    Rgb(236, 238, 242)  // 4: чистый белый (подушка и отворот)
                };
                string[] bedTopMap =
                {
                    "3333333333333333",
                    "3444444444444443",
                    "3444444444444443",
                    "3444444444444443",
                    "3333333333333333",
                    "4444444444444444",
                    "3444444444444443",
                    "0000000000000000",
                    "1222222222222210",
                    "1222221112222210",
                    "1222211211222210",
                    "1222221112222210",
                    "1222222222222210",
                    "1111111111111110",
                    "0000000000000000",
                    "0000000000000000"
                };
                FillPattern(63, bedTopMap, bedTopPal);

                // 64: Кровать бок (свес одеяла, белая полоска простыни, дубовая рама и две ножки)
                int[] bedSidePal =
                {
                    Rgb(128, 22, 22),   // 0: тень одеяла
                    Rgb(176, 36, 34),   // 1: красное одеяло
                    Rgb(234, 236, 240), // 2: белая простыня
                    Rgb(166, 128, 74),  // 3: светлые дубовые доски рамы
                    Rgb(118, 86, 46),   // 4: тёмное дерево / ножки
                    Rgb(34, 30, 28)     // 5: просвет под кроватью между ножками
                };
                string[] bedSideMap =
                {
                    "2222211111111110",
                    "2222211111111110",
                    "2222211111111110",
                    "1111111111111110",
                    "1111111111111110",
                    "1111111111111110",
                    "1111111111111110",
                    "0000000000000000",
                    "3333333333333334",
                    "3433334333334334",
                    "3333333333333334",
                    "4444444444444444",
                    "4345555555555434",
                    "4345555555555434",
                    "4445555555555444",
                    "4445555555555444"
                };
                FillPattern(64, bedSideMap, bedSidePal);
            }

            // Текстуры 65..83: песок, гравий, снег, лёд, глина, кактус, трава, цветы, вода, лава, стекло, кирпичи
            void PutPx(int tex, int x, int y, int c)
            {
                if (x >= 0 && x < 16 && y >= 0 && y < 16) textures[tex][y * 16 + x] = c;
            }

            void DrawFlower(int tex, int petal, int center, int style)
            {
                for (int i = 0; i < 256; i++) textures[tex][i] = -1;
                int stem = Rgb(58, 122, 46), leaf = Rgb(78, 150, 58);
                if (style == 0) // ромашка: круглая голова
                {
                    for (int y = 8; y < 16; y++) PutPx(tex, 7, y, stem);
                    PutPx(tex, 6, 12, leaf); PutPx(tex, 5, 11, leaf); PutPx(tex, 8, 10, leaf); PutPx(tex, 9, 9, leaf);
                    for (int dy = -2; dy <= 2; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                            if (dx * dx + dy * dy <= 8) PutPx(tex, 7 + dx, 5 + dy, petal);
                    PutPx(tex, 7, 5, center);
                }
                else if (style == 1) // тюльпан: чашка с зубцами
                {
                    string[] rows = { ".#.#.", "#####", "#####", ".###." };
                    for (int y = 6; y < 16; y++) PutPx(tex, 7, y, stem);
                    PutPx(tex, 6, 12, leaf); PutPx(tex, 5, 11, leaf); PutPx(tex, 8, 10, leaf); PutPx(tex, 9, 9, leaf);
                    for (int ry = 0; ry < 4; ry++)
                        for (int rx = 0; rx < 5; rx++)
                            if (rows[ry][rx] == '#') PutPx(tex, 5 + rx, 2 + ry, petal);
                    PutPx(tex, 7, 3, center);
                }
                else // два маленьких цветка на тонких стеблях
                {
                    for (int y = 8; y < 16; y++) PutPx(tex, 4, y, stem);
                    for (int y = 6; y < 16; y++) PutPx(tex, 10, y, stem);
                    PutPx(tex, 5, 12, leaf); PutPx(tex, 9, 11, leaf);
                    int[] hx = { 4, 10 }, hy = { 6, 4 };
                    for (int k = 0; k < 2; k++)
                    {
                        PutPx(tex, hx[k] - 1, hy[k], petal); PutPx(tex, hx[k] + 1, hy[k], petal);
                        PutPx(tex, hx[k], hy[k] - 1, petal); PutPx(tex, hx[k], hy[k] + 1, petal);
                        PutPx(tex, hx[k], hy[k], center);
                    }
                }
            }

            void FillBricks(int tex, int baseCol, int mortar, Random rnd)
            {
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int band = y / 4;
                        int off = (band % 2) * 4;
                        bool joint = (y % 4 == 3) || ((x + off) % 8 == 7);
                        if (joint) textures[tex][y * 16 + x] = Shade(mortar, 0.94 + rnd.NextDouble() * 0.1);
                        else
                        {
                            int bid = band * 3 + (x + off) / 8;
                            double k = 0.86 + ((bid * 37) % 7) * 0.035 + (rnd.NextDouble() - 0.5) * 0.07;
                            textures[tex][y * 16 + x] = Shade(baseCol, k);
                        }
                    }
            }

            // Рамка с фаской: сверху-слева светлее, снизу-справа темнее
            void FillBevel(int tex, int baseCol, Random rnd)
            {
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double k = 0.96 + rnd.NextDouble() * 0.08;
                        if (x == 0 || y == 0) k *= 1.18;
                        else if (x == 15 || y == 15) k *= 0.78;
                        textures[tex][y * 16 + x] = Shade(baseCol, k);
                    }
            }

            // Огранённые плитки 4x4 для самоцветов
            void FillFacets(int tex, int baseCol, Random rnd)
            {
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double k = ((x / 4 + y / 4) % 2 == 0) ? 1.1 : 0.86;
                        if (x % 4 == 0 && y % 4 == 0) k *= 1.3;
                        else if (x % 4 == 3 && y % 4 == 3) k *= 0.78;
                        k *= 0.97 + rnd.NextDouble() * 0.06;
                        textures[tex][y * 16 + x] = Shade(baseCol, k);
                    }
            }

            // Руда: камень с вкраплениями
            void FillOre(int tex, int spot, int spot2, int seedNum)
            {
                var r = new Random(seedNum);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(128, 128, 130), 0.86 + r.NextDouble() * 0.22);
                        if (r.Next(11) == 0) c = Rgb(100, 100, 102);
                        textures[tex][y * 16 + x] = c;
                    }
                for (int n = 0; n < 6; n++)
                {
                    int bx = 1 + r.Next(13), by = 1 + r.Next(13);
                    int[] ox = { 0, 1, 0, 1 }, oy = { 0, 0, 1, 1 };
                    for (int k = 0; k < 4; k++)
                    {
                        if (k == 3 && r.Next(2) == 0) continue;
                        int col = r.Next(5) == 0 ? spot2 : Shade(spot, 0.9 + r.NextDouble() * 0.2);
                        PutPx(tex, bx + ox[k], by + oy[k], col);
                    }
                }
            }

            // Текстуры 84..99 терракота, 100..115 цветное стекло, 116..118 сундук, 119..124 блоки материалов, 125..130 руды
            void GenerateBlockTextures(Random rnd)
            {
                for (int t = 84; t <= 130; t++) textures[t] = new int[16 * 16];

                for (int n = 0; n < 16; n++)
                {
                    int wc = ClothCol[n];
                    int terra = Rgb((((wc >> 16) & 255) * 65 + 150 * 35) / 100, (((wc >> 8) & 255) * 65 + 98 * 35) / 100, ((wc & 255) * 65 + 74 * 35) / 100);
                    for (int y = 0; y < 16; y++)
                        for (int x = 0; x < 16; x++)
                        {
                            double k = 0.9 * (0.94 + rnd.NextDouble() * 0.11);
                            if (y % 5 == 4) k *= 0.96;
                            textures[84 + n][y * 16 + x] = Shade(terra, k);

                            // цветное стекло: сплошной цвет с яркой рамкой и бликом (прозрачность задаёт сама отрисовка)
                            double g = 1.0 + (rnd.NextDouble() - 0.5) * 0.06;
                            if (x == 0 || y == 0 || x == 15 || y == 15) g = 0.72;
                            else if ((x == y && x >= 2 && x <= 5) || (x == 3 && y == 5) || (x == 5 && y == 3)) g = 1.45;
                            textures[100 + n][y * 16 + x] = Shade(wc, g);
                        }
                }

                // сундук: 116 крышка, 117 бок, 118 лицо с защёлкой
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int plank = Shade(Rgb(156, 108, 54), 0.92 + rnd.NextDouble() * 0.14);
                        int seam = Rgb(98, 64, 30);
                        int top = plank, side = plank, front = plank;
                        if (y % 4 == 3) side = front = seam;
                        if (x == 0 || x == 15 || y == 0 || y == 15) top = Rgb(92, 60, 28);
                        if (y == 5) front = Rgb(78, 50, 24);              // линия крышки
                        if (x >= 7 && x <= 8 && y >= 4 && y <= 8) front = Rgb(206, 206, 200); // защёлка
                        if (x == 7 && y == 7) front = Rgb(40, 40, 44);
                        textures[116][y * 16 + x] = top;
                        textures[117][y * 16 + x] = side;
                        textures[118][y * 16 + x] = front;
                    }

                // блоки материалов
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(32, 32, 36), 0.85 + rnd.NextDouble() * 0.3);
                        if (rnd.Next(7) == 0) c = Rgb(60, 60, 66);
                        textures[119][y * 16 + x] = c;                    // уголь
                    }
                FillBevel(120, Rgb(214, 216, 220), rnd);                  // железо
                int[] rv = { 3, 12 };
                foreach (int ry in rv) foreach (int rx in rv) { PutPx(120, rx, ry, Rgb(150, 152, 158)); PutPx(120, rx + 1, ry, Rgb(150, 152, 158)); }
                FillBevel(121, Rgb(248, 208, 60), rnd);                   // золото
                for (int y = 1; y < 15; y++)
                    for (int x = 1; x < 15; x++)
                        if ((x + y) % 8 == 0) textures[121][y * 16 + x] = Rgb(255, 238, 140);
                FillFacets(122, Rgb(40, 190, 92), rnd);                   // изумруд
                FillFacets(123, Rgb(92, 226, 214), rnd);                  // алмаз
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(62, 50, 56), 0.88 + rnd.NextDouble() * 0.24);
                        if (x % 8 == 0 || y % 8 == 0) c = Rgb(112, 76, 66);
                        textures[124][y * 16 + x] = c;                    // тёмный сплав
                    }

                // руды: уголь, железо, золото, изумруд, алмаз, тёмный сплав
                FillOre(125, Rgb(34, 34, 38), Rgb(70, 70, 78), 11);
                FillOre(126, Rgb(216, 176, 152), Rgb(180, 130, 104), 12);
                FillOre(127, Rgb(244, 204, 60), Rgb(255, 238, 140), 13);
                FillOre(128, Rgb(44, 200, 100), Rgb(150, 240, 170), 14);
                FillOre(129, Rgb(96, 232, 224), Rgb(210, 255, 252), 15);
                FillOre(130, Rgb(86, 58, 66), Rgb(200, 116, 72), 16);
            }

            void Speckle(int tex, int baseCol, int c2, int c3, double chance, int seedNum)
            {
                var r = new Random(seedNum);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(baseCol, 0.93 + r.NextDouble() * 0.13);
                        double p = r.NextDouble();
                        if (p < chance) c = c2;
                        else if (p < chance * 1.7) c = c3;
                        textures[tex][y * 16 + x] = c;
                    }
            }

            void Frame16(int tex, int inset, int col)
            {
                for (int i = inset; i < 16 - inset; i++)
                {
                    PutPx(tex, i, inset, col); PutPx(tex, i, 15 - inset, col);
                    PutPx(tex, inset, i, col); PutPx(tex, 15 - inset, i, col);
                }
            }

            void StoneBricksTex(int tex, int seedNum)
            {
                var r = new Random(seedNum);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int off = (y / 8) * 8;
                        bool joint = y % 8 == 7 || (x + off) % 16 == 15;
                        textures[tex][y * 16 + x] = Shade(Rgb(128, 128, 130), joint ? 0.62 : 0.92 + r.NextDouble() * 0.14 + (y % 8 == 0 ? 0.1 : 0));
                    }
            }

            // 131..144 камень и кварц, 145..147 торцы базальта, колонны и резного кварца
            void GenerateStoneTextures()
            {
                for (int t = 131; t <= 149; t++) textures[t] = new int[16 * 16];
                var rf = new Random(148);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        textures[148][y * 16 + x] = Shade(Rgb(100, 68, 44), (x % 4 < 2 ? 0.72 : 1.05) * (0.92 + rf.NextDouble() * 0.16)); // борозды
                        textures[149][y * 16 + x] = Shade(Rgb(164, 134, 84), (rf.Next(9) == 0 ? 0.78 : 1.0) * (0.93 + rf.NextDouble() * 0.12));
                    }
                int white = Rgb(232, 228, 220), shadow = Rgb(200, 192, 180);

                Speckle(131, Rgb(158, 158, 160), Rgb(146, 146, 148), Rgb(168, 168, 170), 0.08, 101);
                Frame16(131, 0, Rgb(112, 112, 114));
                Speckle(132, Rgb(142, 144, 148), Rgb(132, 134, 138), Rgb(158, 160, 164), 0.06, 102);
                Frame16(132, 0, Rgb(176, 178, 182));
                Frame16(132, 2, Rgb(122, 124, 128));

                StoneBricksTex(133, 103);                       // мшистые кирпичи
                var rm = new Random(104);
                for (int n = 0; n < 9; n++)
                {
                    int bx = rm.Next(16), by = rm.Next(16);
                    for (int k = 0; k < 7; k++)
                        PutPx(133, bx + rm.Next(-2, 3), by + rm.Next(-1, 2), Shade(Rgb(82, 128, 54), 0.85 + rm.NextDouble() * 0.3));
                }
                StoneBricksTex(134, 105);                       // треснутые кирпичи
                int dark = Rgb(58, 58, 62);
                int[] crx = { 3, 4, 4, 5, 6, 6, 7, 11, 10, 10, 9, 9, 8, 13, 12, 2, 3 };
                int[] cry = { 0, 1, 2, 3, 3, 4, 5, 8, 9, 10, 11, 12, 13, 2, 3, 10, 11 };
                for (int i = 0; i < crx.Length; i++) PutPx(134, crx[i], cry[i], dark);

                Speckle(135, Rgb(204, 204, 206), Rgb(140, 142, 146), Rgb(236, 236, 238), 0.17, 106); // диорит
                Speckle(136, Rgb(156, 108, 90), Rgb(104, 72, 66), Rgb(196, 150, 128), 0.17, 107);    // гранит
                Speckle(137, Rgb(134, 136, 134), Rgb(104, 106, 104), Rgb(162, 162, 158), 0.15, 108); // андезит

                var rb = new Random(109);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double stripe = (x % 5 == 0) ? 0.68 : (x % 5 == 2) ? 1.16 : 1.0;
                        textures[138][y * 16 + x] = Shade(Rgb(82, 82, 90), stripe * (0.9 + rb.NextDouble() * 0.2));
                        int d = Math.Max(Math.Abs(x * 2 - 15), Math.Abs(y * 2 - 15));
                        textures[145][y * 16 + x] = Shade(Rgb(90, 90, 98), ((d / 4) % 2 == 0 ? 0.86 : 1.1) * (0.92 + rb.NextDouble() * 0.16));
                    }

                Speckle(139, white, shadow, Rgb(246, 244, 238), 0.05, 110);      // кварцевый блок
                Frame16(139, 0, shadow);
                FillOre(140, Rgb(234, 228, 218), Rgb(255, 252, 246), 17);        // кварцевая руда

                Speckle(141, white, shadow, white, 0.04, 111);                    // резной кварц: бок
                Frame16(141, 0, shadow); Frame16(141, 3, Rgb(184, 174, 160));
                for (int i = 6; i <= 9; i++) { PutPx(141, i, 6, shadow); PutPx(141, i, 9, shadow); PutPx(141, 6, i, shadow); PutPx(141, 9, i, shadow); }
                Speckle(147, white, shadow, white, 0.04, 112);                    // резной кварц: верх
                Frame16(147, 1, Rgb(184, 174, 160)); Frame16(147, 4, shadow); Frame16(147, 6, Rgb(184, 174, 160));

                Speckle(142, white, Rgb(222, 216, 206), white, 0.06, 113);        // колонна: бок с желобками
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                        if (x % 4 == 1) textures[142][y * 16 + x] = shadow;
                        else if (x % 4 == 2) textures[142][y * 16 + x] = Rgb(248, 246, 242);
                Speckle(146, white, shadow, white, 0.04, 114);                    // колонна: торец
                Frame16(146, 0, shadow); Frame16(146, 4, Rgb(184, 174, 160));

                Speckle(143, white, shadow, white, 0.04, 115);                    // кварцевые кирпичи
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                        if (y % 8 == 7 || (x + (y / 8) * 8) % 16 == 15) textures[143][y * 16 + x] = Rgb(180, 170, 156);

                Speckle(144, Rgb(238, 235, 228), Rgb(232, 228, 220), Rgb(243, 241, 236), 0.1, 116); // гладкий кварц
            }

            void GenerateNatureTextures()
            {
                for (int t = 65; t <= 83; t++) textures[t] = new int[16 * 16];
                var rnd = new Random(2024);

                // 65 песок
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(224, 208, 158), 0.93 + rnd.NextDouble() * 0.14);
                        if (rnd.Next(14) == 0) c = Rgb(194, 176, 126);
                        textures[65][y * 16 + x] = c;
                    }

                // 66 гравий: мелкие камешки 2x2
                int[] gp = { Rgb(122, 120, 118), Rgb(144, 140, 136), Rgb(100, 98, 98), Rgb(162, 152, 142), Rgb(86, 82, 80) };
                var blob = new int[8, 8];
                for (int by = 0; by < 8; by++)
                    for (int bx = 0; bx < 8; bx++) blob[by, bx] = rnd.Next(5);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double k = (x % 2 == 0 && y % 2 == 0) ? 1.12 : (x % 2 == 1 && y % 2 == 1) ? 0.82 : 1.0;
                        textures[66][y * 16 + x] = Shade(gp[blob[y / 2, x / 2]], k);
                    }

                // 67 снег
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(246, 249, 252), 0.95 + rnd.NextDouble() * 0.05);
                        if (rnd.Next(12) == 0) c = Rgb(220, 231, 244);
                        textures[67][y * 16 + x] = c;
                    }

                // 68 лёд: светлые диагональные полосы
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(150, 196, 244), 0.95 + rnd.NextDouble() * 0.1);
                        if ((x + y) % 7 == 0) c = Rgb(206, 234, 255);
                        else if (rnd.Next(14) == 0) c = Rgb(122, 170, 226);
                        textures[68][y * 16 + x] = c;
                    }

                // 69 глина
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(158, 164, 176), 0.94 + rnd.NextDouble() * 0.1);
                        if (rnd.Next(18) == 0) c = Rgb(134, 140, 154);
                        textures[69][y * 16 + x] = c;
                    }

                // 70 кактус (бок): вертикальные рёбра и иголки; 71 кактус (верх)
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = Shade(Rgb(50, 126, 54), 0.94 + rnd.NextDouble() * 0.1);
                        if (x % 4 == 0 || x == 15) c = Rgb(32, 94, 42);
                        else if ((x * 3 + y * 5) % 11 == 0) c = Rgb(214, 222, 170);
                        textures[70][y * 16 + x] = c;

                        int d = Math.Min(Math.Min(x, 15 - x), Math.Min(y, 15 - y));
                        int t = d == 0 ? Rgb(32, 94, 42) : d < 3 ? Rgb(50, 126, 54) : Rgb(74, 150, 72);
                        if ((x == 7 || x == 8) && (y == 7 || y == 8)) t = Rgb(40, 110, 48);
                        textures[71][y * 16 + x] = t;
                    }

                // 72 высокая трава: прозрачный фон и стебли разной высоты
                for (int i = 0; i < 256; i++) textures[72][i] = -1;
                int[] bladeX = { 1, 3, 5, 7, 9, 11, 13, 14 };
                int[] bladeH = { 9, 12, 7, 14, 10, 8, 12, 6 };
                int[] bladeLean = { 1, -1, 0, 1, -1, 1, 0, -1 };
                for (int k = 0; k < bladeX.Length; k++)
                    for (int y = 15; y > 15 - bladeH[k]; y--)
                    {
                        int xx = bladeX[k] + (bladeLean[k] * (15 - y)) / 5;
                        if (xx < 0 || xx > 15) continue;
                        int level = 15 - y;
                        int c = level > bladeH[k] - 3 ? Rgb(132, 190, 88) : level > bladeH[k] / 2 ? Rgb(90, 156, 62) : Rgb(60, 112, 44);
                        textures[72][y * 16 + xx] = c;
                    }

                // 73..78 цветы: красный, жёлтый, синий, белый, розовый, фиолетовый
                DrawFlower(73, Rgb(214, 48, 44), Rgb(250, 214, 80), 0);
                DrawFlower(74, Rgb(242, 200, 40), Rgb(190, 120, 24), 1);
                DrawFlower(75, Rgb(70, 110, 224), Rgb(226, 236, 255), 2);
                DrawFlower(76, Rgb(244, 244, 240), Rgb(240, 190, 50), 0);
                DrawFlower(77, Rgb(240, 130, 176), Rgb(255, 232, 120), 1);
                DrawFlower(78, Rgb(150, 80, 200), Rgb(248, 228, 120), 2);

                // 79 вода
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double k = 0.92 + 0.12 * Math.Sin((x + y * 0.5) * 1.1) + rnd.NextDouble() * 0.06;
                        int c = Shade(Rgb(46, 104, 196), k);
                        if (((x * 3 + y * 7) % 23) == 0) c = Rgb(120, 172, 240);
                        textures[79][y * 16 + x] = c;
                    }

                // 80 лава: тёмная корка и раскалённые пятна
                int[] lavaPal = { Rgb(110, 22, 8), Rgb(190, 56, 10), Rgb(236, 108, 16), Rgb(255, 168, 40), Rgb(255, 220, 96) };
                var grid6 = new double[6, 6];
                for (int gy = 0; gy < 6; gy++)
                    for (int gx = 0; gx < 6; gx++) grid6[gy, gx] = rnd.NextDouble();
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double gx = x * 6.0 / 16, gy = y * 6.0 / 16;
                        int x0 = (int)gx, y0 = (int)gy;
                        double fx = gx - x0, fy = gy - y0;
                        int x1 = (x0 + 1) % 6, y1 = (y0 + 1) % 6;
                        double v = grid6[y0, x0] * (1 - fx) * (1 - fy) + grid6[y0, x1] * fx * (1 - fy)
                                 + grid6[y1, x0] * (1 - fx) * fy + grid6[y1, x1] * fx * fy;
                        v += (rnd.NextDouble() - 0.5) * 0.25;
                        int idx = Math.Max(0, Math.Min(4, (int)(v * 5)));
                        textures[80][y * 16 + x] = lavaPal[idx];
                    }

                // 81 стекло: рамка и блик, остальное прозрачно
                for (int i = 0; i < 256; i++) textures[81][i] = -1;
                for (int i = 0; i < 16; i++)
                {
                    PutPx(81, i, 0, Rgb(196, 226, 240)); PutPx(81, i, 15, Rgb(196, 226, 240));
                    PutPx(81, 0, i, Rgb(196, 226, 240)); PutPx(81, 15, i, Rgb(196, 226, 240));
                }
                for (int i = 3; i <= 6; i++) PutPx(81, i, i, Rgb(255, 255, 255));
                PutPx(81, 3, 5, Rgb(255, 255, 255)); PutPx(81, 5, 3, Rgb(255, 255, 255));
                PutPx(81, 9, 9, Rgb(236, 246, 252)); PutPx(81, 10, 10, Rgb(236, 246, 252));

                GenerateBlockTextures(rnd);
                GenerateStoneTextures();

                // 82 кирпичи, 83 песчаные кирпичи
                FillBricks(82, Rgb(158, 64, 50), Rgb(180, 174, 164), rnd);
                FillBricks(83, Rgb(222, 204, 152), Rgb(184, 164, 118), rnd);
            }

            void FillPattern(int texId, string[] rows, int[] palette)
            {
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                        textures[texId][y * 16 + x] = palette[rows[y][x] - '0'];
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
                if (h < 18 || h > 52 || h <= SEA_LEVEL || Biome(tx, tz) == 1) return; // не в воде и не в пустыне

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
                ushort leaf = LeafBlock(w), log = LogBlock(w);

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
                            ushort cur = c.Data[idx];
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
                ushort planks = (ushort)(slot.Block + 1);
                if (FreeSpace(planks) < 4) return;
                slot.Count--;
                AddItem(planks, 4);
            }

            int FreeSpace(ushort block)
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
                    // БЫЛО: <= RADIUS + 1 (строка 724)
                    if (Math.Max(Math.Abs(c.CX - pcx), Math.Abs(c.CZ - pcz)) <= renderRadius + 1) continue;

                    loaded.RemoveAt(i);
                    int gx = c.CX & (GRID - 1), gz = c.CZ & (GRID - 1);
                    if (grid[gx, gz] == c) grid[gx, gz] = null;
                    if (c.Modified) savedChunks[ChunkKey(c.CX, c.CZ)] = c;
                    if (c.List != 0) { deadLists.Add(c.List); c.List = 0; }
                    if (c.List2 != 0) { deadLists.Add(c.List2); c.List2 = 0; }
                }

                int budget = unlimited ? int.MaxValue : 3;
                // БЫЛО: d <= RADIUS (строка 734)
                for (int d = 0; d <= renderRadius && budget > 0; d++)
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

            ushort GetBlock(int x, int y, int z)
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

        // Целый куб: через него нельзя пройти (песок, лёд, стекло и т.д. тоже целые)
        static bool IsFull(ushort b)
        {
            if (b == AIR) return false;
            if (b < SHAPED0) return true;
            if (b >= 142 && b <= 150) return true;
            return (b >= SAND && b <= CLAY) || b == GLASS || b == BRICK || b == SANDBRICK
                || (b >= TERRA0 && b < CHEST) || (b >= BLOCK0 && b <= ORE0 + 5)
                || (b >= SMOOTH_STONE && b <= PATH);
        }
        // Непрозрачный куб: закрывает грани соседей
        static bool IsOpaque(ushort b) { return IsFull(b) && b != ICE && b != GLASS && !IsStained(b); }
        static bool IsStained(ushort b) { return b >= STAINED0 && b < CHEST; }
        static bool IsBed(ushort b) { return b == 151 || (b >= BED0 && b < BED0 + 16); }
        static int BedColor(ushort b) { return b == 151 ? 14 : b - BED0; }
        static bool IsPlant(ushort b) { return b >= TALLGRASS && b < WATER; }
        static bool IsLiquid(ushort b) { return b == WATER || b == LAVA; }
        static bool IsReplaceable(ushort b) { return b == AIR || IsLiquid(b); }
        // блоки неполной формы: выбираются по своим частям
        static bool IsPartial(ushort b) { return IsShaped(b) || IsBed(b) || b == CACTUS || b == CHEST || IsPlant(b); }
        // грань блока b закрыта соседом n
        static bool Hidden(ushort b, ushort n) { return IsOpaque(n) || (n == b && b == GLASS); }
        // 0 полублок, 1 ступени, 2 забор, 3 люк, 4 стена; -1 - обычный блок
        static int ShapeOf(ushort b)
        {
            if (b >= SHAPED0 && b < 142) return (b - SHAPED0) / 24;
            if (b >= STONE0 && b < STONE0 + 96) { int sh = (b - STONE0) / 32; return sh == 2 ? 4 : sh; }
            return -1;
        }
        static bool IsShaped(ushort b) { return ShapeOf(b) >= 0; }
        static readonly ushort[] StoneBase =
        {
            STONE, 142, SMOOTH_STONE, POLISHED, 145, MOSSY, CRACKED, DIORITE, GRANITE, ANDESITE, BASALT,
            146, BRICK, SANDBRICK, QUARTZ, QUARTZ_SMOOTH, QUARTZ_BRICKS
        };
        // из какого целого блока сделан блок особой формы и какая у него текстура
        static ushort ShapedBase(ushort b) { return b >= STONE0 ? StoneBase[(b - STONE0) % 32] : MaterialBase((b - SHAPED0) % 24); }
        static int ShapedTex(ushort b)
        {
            if (b < STONE0) return MaterialTex((b - SHAPED0) % 24);
            int top, side, bottom;
            BlockTextures(ShapedBase(b), out top, out side, out bottom);
            return side;
        }
        static bool IsSlab(ushort b) { return ShapeOf(b) == 0; }


        static bool IsFence(ushort b) { return ShapeOf(b) == 2; }
        static bool IsWall(ushort b) { return ShapeOf(b) == 4; }
            static bool IsTrapdoor(ushort b) { return ShapeOf(b) == 3; }
            static int MaterialTex(int m) { return m < 8 ? 8 + 4 * m : 38 + (m - 8); }
            static ushort MaterialBase(int m) { return m < 8 ? PlankBlock(m) : (ushort)(30 + (m - 8)); }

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

        static void BedStep(int f, out int dx, out int dz)
        {
            dx = f == 1 ? 1 : f == 3 ? -1 : 0;
            dz = f == 0 ? 1 : f == 2 ? -1 : 0;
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
                ushort b = GetBlock(x, y, z);
                return IsFence(b) || IsFull(b);
            }

            bool WallLink(int x, int y, int z)
            {
                ushort b = GetBlock(x, y, z);
                return IsWall(b) || IsFull(b);
            }

            // Стена: толстый столб и невысокие перемычки к соседним стенам и целым блокам
            int AddWall(int x, int y, int z, int n, double post, double arm)
            {
                SetBox(n++, 0.25, 0, 0.25, 0.75, post, 0.75);
                if (WallLink(x + 1, y, z)) SetBox(n++, 0.75, 0, 0.3125, 1, arm, 0.6875);
                if (WallLink(x - 1, y, z)) SetBox(n++, 0, 0, 0.3125, 0.25, arm, 0.6875);
                if (WallLink(x, y, z + 1)) SetBox(n++, 0.3125, 0, 0.75, 0.6875, arm, 1);
                if (WallLink(x, y, z - 1)) SetBox(n++, 0.3125, 0, 0, 0.6875, arm, 0.25);
                return n;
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
        int BlockBoxes(int x, int y, int z, ushort id, byte meta, bool collision)
        {
            if (IsBed(id))
            {
                SetBox(0, 0, 0, 0, 1, 0.5625, 1);
                return 1;
            }
            if (id == CACTUS) { SetBox(0, 0.0625, 0, 0.0625, 0.9375, 1, 0.9375); return 1; }
            if (id == CHEST) { SetBox(0, 0.0625, 0, 0.0625, 0.9375, 0.875, 0.9375); return 1; }
            if (IsPlant(id))
            {
                if (collision) return 0;                       // сквозь траву и цветы проходят
                SetBox(0, 0.15, 0, 0.15, 0.85, 0.85, 0.85);    // но выбирать их можно
                return 1;
            }
            if (IsLiquid(id)) return 0;                        // жидкость не твёрдая и не выбирается
            if (!IsShaped(id)) { SetBox(0, 0, 0, 0, 1, 1, 1); return 1; }

            switch (ShapeOf(id))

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
                    case 4:
                        return AddWall(x, y, z, 0, 1.0, collision ? 1.0 : 0.875);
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
                ushort b = GetBlock(x, y, z);
                if (b != AIR) n = BlockBoxes(x, y, z, b, GetMeta(x, y, z), collision);
                if (collision && IsFence(GetBlock(x, y - 1, z))) n = AddFence(x, y - 1, z, n, 0.5, true);
                if (collision && IsWall(GetBlock(x, y - 1, z))) n = AddWall(x, y - 1, z, n, 0.5, 0.5);
                return n;
            }

            // Пересекается ли брусок (x1..x2, y1..y2, z1..z2) с чем-то твёрдым в клетке
            bool CellSolid(int bx, int by, int bz, double ax1, double ay1, double az1, double ax2, double ay2, double az2)
            {
                ushort b = GetBlock(bx, by, bz);
            if (IsFull(b)) return true;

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
                public int Health = 10;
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
                public ushort Block;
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

                    ushort b = GetBlock(x, y, z);
                if (b != AIR && (rayLiquids || !IsLiquid(b)))
                {
                    if (IsPartial(b))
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

                if (screen != SCREEN_GAME)
                {
                    DrawHud(w, h);
                    glc.SwapBuffers();
                    return;
                }

                // Камера
                double cosP = Math.Cos(pitch);
                double fx = Math.Sin(yaw) * cosP, fy = Math.Sin(pitch), fz = Math.Cos(yaw) * cosP;
                double ex = px, ey = py + 1.62, ez = pz;
                ushort camB = GetBlock((int)Math.Floor(ex), (int)Math.Floor(ey), (int)Math.Floor(ez));
                camLiquid = camB == WATER ? 1 : camB == LAVA ? 2 : 0; // камера под водой или в лаве

                float fogEnd = renderRadius * 14f;
                GL.Fog(FogParameter.FogStart, fogEnd * 0.55f);
                GL.Fog(FogParameter.FogEnd, fogEnd);
                Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView((float)(fov * Math.PI / 180), (float)w / h, 0.1f, fogEnd + 40f);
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
                GL.Enable(EnableCap.AlphaTest);                 // прозрачные пиксели травы и стекла отбрасываются
                GL.AlphaFunc(AlphaFunction.Greater, 0.5f);
                DrawChunks(ex, ez, false);
                GL.Disable(EnableCap.AlphaTest);
                GL.Enable(EnableCap.Blend);                     // вода и лёд поверх всего остального
                GL.BlendFunc(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha);
                GL.DepthMask(false);
                DrawChunks(ex, ez, true);
                GL.DepthMask(true);
                GL.Disable(EnableCap.Blend);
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
                if (hasTarget && !inventoryOpen && gameMode != SPECTATOR) DrawOutline(target.X, target.Y, target.Z, target.Block);

                foreach (Pig pig in pigs) DrawPig(pig);
                DrawDrops();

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
                if (c.List2 == 0) c.List2 = GL.GenLists(1);

                int ox = c.CX * CHUNK, oz = c.CZ * CHUNK;
                bool anyTrans = false;

                // первый список: всё непрозрачное, трава, цветы, стекло, лава
                GL.NewList(c.List, ListMode.Compile);
                GL.Begin(BeginMode.Quads);
                for (int y = 0; y <= c.MaxY; y++)
                    for (int lz = 0; lz < CHUNK; lz++)
                        for (int lx = 0; lx < CHUNK; lx++)
                        {
                            int idx = (y * CHUNK + lz) * CHUNK + lx;
                            ushort b = c.Data[idx];
                            if (b == AIR) continue;

                            int x = ox + lx, z = oz + lz;
                            if (b == WATER || b == ICE || IsStained(b)) { anyTrans = true; continue; } // уйдут во второй список
                            if (b == LAVA) { EmitLiquid(x, y, z, b); continue; }
                            if (IsPlant(b)) { EmitPlant(x, y, z, b); continue; }
                            if (b == CACTUS) { EmitCactus(x, y, z); continue; }
                            if (IsBed(b)) { EmitBed(x, y, z, c.Meta[idx], b); continue; }
                            if (b == CHEST) { EmitChest(x, y, z, c.Meta[idx]); continue; }
                            if (IsShaped(b)) { EmitShaped(x, y, z, b, c.Meta[idx]); continue; }
                            if (b == QUARTZ_PILLAR || b == BASALT) { EmitPillar(x, y, z, b, c.Meta[idx]); continue; }

                            int top, side, bottom;
                            BlockTextures(b, out top, out side, out bottom);

                            // грань рисуем, если за ней нет непрозрачного блока
                            if (!Hidden(b, GetBlock(x, y + 1, z)))
                                Face(top, 1.0f, x, y + 1, z, x, y + 1, z + 1, x + 1, y + 1, z + 1, x + 1, y + 1, z);
                            if (y > 0 && !Hidden(b, GetBlock(x, y - 1, z)))
                                Face(bottom, 0.5f, x, y, z, x + 1, y, z, x + 1, y, z + 1, x, y, z + 1);
                            if (!Hidden(b, GetBlock(x + 1, y, z)))
                                Face(side, 0.75f, x + 1, y, z, x + 1, y + 1, z, x + 1, y + 1, z + 1, x + 1, y, z + 1);
                            if (!Hidden(b, GetBlock(x - 1, y, z)))
                                Face(side, 0.75f, x, y, z + 1, x, y + 1, z + 1, x, y + 1, z, x, y, z);
                            if (!Hidden(b, GetBlock(x, y, z + 1)))
                                Face(side, 0.62f, x + 1, y, z + 1, x + 1, y + 1, z + 1, x, y + 1, z + 1, x, y, z + 1);
                            if (!Hidden(b, GetBlock(x, y, z - 1)))
                                Face(side, 0.62f, x, y, z, x, y + 1, z, x + 1, y + 1, z, x + 1, y, z);
                        }
                GL.End();
                GL.EndList();

                // второй список: вода и лёд рисуются отдельно, с прозрачностью
                GL.NewList(c.List2, ListMode.Compile);
                if (anyTrans)
                {
                    GL.Begin(BeginMode.Quads);
                    for (int y = 0; y <= c.MaxY; y++)
                        for (int lz = 0; lz < CHUNK; lz++)
                            for (int lx = 0; lx < CHUNK; lx++)
                            {
                                ushort b = c.Data[(y * CHUNK + lz) * CHUNK + lx];
                                if (b == WATER) EmitLiquid(ox + lx, y, oz + lz, b);
                                else if (b == ICE || IsStained(b)) EmitTrans(ox + lx, y, oz + lz, b);
                            }
                    GL.End();
                }
                GL.EndList();
            }

            // Грань с повёрнутой на 90 градусов текстурой, если turn = true
            static void FaceT(bool turn, int tex, float shade,
                              int ax, int ay, int az, int bx, int by, int bz,
                              int cx, int cy, int cz, int dx, int dy, int dz)
            {
                if (turn) Face(tex, shade, bx, by, bz, cx, cy, cz, dx, dy, dz, ax, ay, az);
                else Face(tex, shade, ax, ay, az, bx, by, bz, cx, cy, cz, dx, dy, dz);
            }

            // Колонна (кварц, базальт): meta 0 - стоит, 1 - лежит вдоль X, 2 - лежит вдоль Z
            void EmitPillar(int x, int y, int z, ushort b, byte meta)
            {
                int end, side, unused;
                BlockTextures(b, out end, out side, out unused);
                int axis = meta & 3;
                bool ax = axis == 1, az = axis == 2;

                if (!Hidden(b, GetBlock(x, y + 1, z)))
                    FaceT(ax, axis == 0 ? end : side, 1.0f, x, y + 1, z, x, y + 1, z + 1, x + 1, y + 1, z + 1, x + 1, y + 1, z);
                if (y > 0 && !Hidden(b, GetBlock(x, y - 1, z)))
                    FaceT(az, axis == 0 ? end : side, 0.5f, x, y, z, x + 1, y, z, x + 1, y, z + 1, x, y, z + 1);
                if (!Hidden(b, GetBlock(x + 1, y, z)))
                    FaceT(az, ax ? end : side, 0.75f, x + 1, y, z, x + 1, y + 1, z, x + 1, y + 1, z + 1, x + 1, y, z + 1);
                if (!Hidden(b, GetBlock(x - 1, y, z)))
                    FaceT(az, ax ? end : side, 0.75f, x, y, z + 1, x, y + 1, z + 1, x, y + 1, z, x, y, z);
                if (!Hidden(b, GetBlock(x, y, z + 1)))
                    FaceT(ax, az ? end : side, 0.62f, x + 1, y, z + 1, x + 1, y + 1, z + 1, x, y + 1, z + 1, x, y, z + 1);
                if (!Hidden(b, GetBlock(x, y, z - 1)))
                    FaceT(ax, az ? end : side, 0.62f, x, y, z, x, y + 1, z, x + 1, y + 1, z, x + 1, y, z);
            }

            // Грань с дробными координатами и прозрачностью
            static void FaceF(int tex, float shade, float alpha,
                              float ax, float ay, float az, float bx, float by, float bz,
                              float cx, float cy, float cz, float dx, float dy, float dz)
            {
                float u0 = (tex - 1) / 256f + 0.0002f, u1 = tex / 256f - 0.0002f;
                GL.Color4(shade, shade, shade, alpha);
                GL.TexCoord2(u0, 1f); GL.Vertex3(ax, ay, az);
                GL.TexCoord2(u0, 0f); GL.Vertex3(bx, by, bz);
                GL.TexCoord2(u1, 0f); GL.Vertex3(cx, cy, cz);
                GL.TexCoord2(u1, 1f); GL.Vertex3(dx, dy, dz);
            }

            // Вода и лава: поверхность чуть ниже края клетки, грани между одинаковыми жидкостями не рисуем
            void EmitLiquid(int x, int y, int z, ushort b)
            {
                bool lava = b == LAVA;
                int tex = lava ? 80 : 79;
                float a = lava ? 1f : 0.62f;
                float kTop = 1f, kBot = lava ? 1f : 0.5f, kX = lava ? 1f : 0.8f, kZ = lava ? 1f : 0.7f; // лава светится
                ushort up = GetBlock(x, y + 1, z);
                float hh = up == b ? 1f : 0.875f;
                float fx = x, fy = y, fz = z;

                if (up != b && !IsOpaque(up))
                    FaceF(tex, kTop, a, fx, fy + hh, fz, fx, fy + hh, fz + 1, fx + 1, fy + hh, fz + 1, fx + 1, fy + hh, fz);
                ushort dn = GetBlock(x, y - 1, z);
                if (y > 0 && dn != b && !IsFull(dn))
                    FaceF(tex, kBot, a, fx, fy, fz, fx + 1, fy, fz, fx + 1, fy, fz + 1, fx, fy, fz + 1);
                ushort n = GetBlock(x + 1, y, z);
                if (n != b && !IsFull(n))
                    FaceF(tex, kX, a, fx + 1, fy, fz, fx + 1, fy + hh, fz, fx + 1, fy + hh, fz + 1, fx + 1, fy, fz + 1);
                n = GetBlock(x - 1, y, z);
                if (n != b && !IsFull(n))
                    FaceF(tex, kX, a, fx, fy, fz + 1, fx, fy + hh, fz + 1, fx, fy + hh, fz, fx, fy, fz);
                n = GetBlock(x, y, z + 1);
                if (n != b && !IsFull(n))
                    FaceF(tex, kZ, a, fx + 1, fy, fz + 1, fx + 1, fy + hh, fz + 1, fx, fy + hh, fz + 1, fx, fy, fz + 1);
                n = GetBlock(x, y, z - 1);
                if (n != b && !IsFull(n))
                    FaceF(tex, kZ, a, fx, fy, fz, fx, fy + hh, fz, fx + 1, fy + hh, fz, fx + 1, fy, fz);
            }

            // Лёд и цветное стекло: целый полупрозрачный куб
            void EmitTrans(int x, int y, int z, ushort b)
            {
                int tex = b == ICE ? 68 : b - 102;
                float a = b == ICE ? 0.78f : 0.6f;
                float fx = x, fy = y, fz = z;
                ushort n = GetBlock(x, y + 1, z);
                if (n != b && !IsOpaque(n))
                    FaceF(tex, 1f, a, fx, fy + 1, fz, fx, fy + 1, fz + 1, fx + 1, fy + 1, fz + 1, fx + 1, fy + 1, fz);
                n = GetBlock(x, y - 1, z);
                if (y > 0 && n != b && !IsOpaque(n))
                    FaceF(tex, 0.5f, a, fx, fy, fz, fx + 1, fy, fz, fx + 1, fy, fz + 1, fx, fy, fz + 1);
                n = GetBlock(x + 1, y, z);
                if (n != b && !IsOpaque(n))
                    FaceF(tex, 0.75f, a, fx + 1, fy, fz, fx + 1, fy + 1, fz, fx + 1, fy + 1, fz + 1, fx + 1, fy, fz + 1);
                n = GetBlock(x - 1, y, z);
                if (n != b && !IsOpaque(n))
                    FaceF(tex, 0.75f, a, fx, fy, fz + 1, fx, fy + 1, fz + 1, fx, fy + 1, fz, fx, fy, fz);
                n = GetBlock(x, y, z + 1);
                if (n != b && !IsOpaque(n))
                    FaceF(tex, 0.62f, a, fx + 1, fy, fz + 1, fx + 1, fy + 1, fz + 1, fx, fy + 1, fz + 1, fx, fy, fz + 1);
                n = GetBlock(x, y, z - 1);
                if (n != b && !IsOpaque(n))
                    FaceF(tex, 0.62f, a, fx, fy, fz, fx, fy + 1, fz, fx + 1, fy + 1, fz, fx + 1, fy, fz);
            }

            // Трава и цветы: две плоскости крест-накрест
            void EmitPlant(int x, int y, int z, ushort b)
            {
                int tex = b - 86;
                const float lo = 0.1f, hi = 0.9f, s = 0.95f;
                float fx = x, fy = y, fz = z;
                FaceF(tex, s, 1f, fx + lo, fy, fz + lo, fx + lo, fy + 1, fz + lo, fx + hi, fy + 1, fz + hi, fx + hi, fy, fz + hi);
                FaceF(tex, s, 1f, fx + hi, fy, fz + lo, fx + hi, fy + 1, fz + lo, fx + lo, fy + 1, fz + hi, fx + lo, fy, fz + hi);
            }

            // Кактус: чуть уже клетки, сверху своя текстура
            void EmitCactus(int x, int y, int z)
            {
                const double i = 0.0625;
                Box(70, x + i, y, z + i, x + 1 - i, y + 1, z + 1 - i, 12, x, y, z); // 12 = верх и низ рисуем отдельно
                if (GetBlock(x, y + 1, z) != CACTUS)
                {
                    float fx = x, fy = y + 1, fz = z, e = (float)i;
                    FaceF(71, 1f, 1f, fx + e, fy, fz + e, fx + e, fy, fz + 1 - e, fx + 1 - e, fy, fz + 1 - e, fx + 1 - e, fy, fz + e);
                }
            }

            // Блок особой формы: рисуем каждую его часть, а грани, прижатые к целому соседу, пропускаем
            void EmitShaped(int x, int y, int z, ushort id, byte meta)
            {
                int tex = ShapedTex(id);
                int nf = 0;
                if (IsOpaque(GetBlock(x - 1, y, z))) nf |= 1;
                if (IsOpaque(GetBlock(x + 1, y, z))) nf |= 2;
                if (IsOpaque(GetBlock(x, y - 1, z))) nf |= 4;
                if (IsOpaque(GetBlock(x, y + 1, z))) nf |= 8;
                if (IsOpaque(GetBlock(x, y, z - 1))) nf |= 16;
                if (IsOpaque(GetBlock(x, y, z + 1))) nf |= 32;

                int n = BlockBoxes(x, y, z, id, meta, false);
                for (int i = 0; i < n; i++)
                    Box(tex, x + boxes[i, 0], y + boxes[i, 1], z + boxes[i, 2],
                        x + boxes[i, 3], y + boxes[i, 4], z + boxes[i, 5], nf, x, y, z);
            }
        // Кровать из двух половинок (ножная и изголовье): ножки, рама, матрас цвета кровати и подушка на изголовье
        void EmitBed(int x, int y, int z, byte meta, ushort id)
        {
            int wool = 38 + BedColor(id);
            bool head = (meta & 4) != 0;
            int dx, dz;
            BedStep(meta & 3, out dx, out dz);
            const int wood = 8; // доски
            const double leg = 0.1875;

            // грань между половинками кровати не рисуем
            int nf = 0;
            if (dx > 0) nf = head ? 1 : 2;
            else if (dx < 0) nf = head ? 2 : 1;
            else if (dz > 0) nf = head ? 16 : 32;
            else nf = head ? 32 : 16;

            // ножки у дальнего от соседней половинки края
            bool outPos = head ? (dx + dz > 0) : (dx + dz < 0);
            double a0 = outPos ? 1 - leg : 0;
            if (dx != 0)
            {
                Box(wood, x + a0, y, z, x + a0 + leg, y + leg, z + leg, 0, x, y, z);
                Box(wood, x + a0, y, z + 1 - leg, x + a0 + leg, y + leg, z + 1, 0, x, y, z);
            }
            else
            {
                Box(wood, x, y, z + a0, x + leg, y + leg, z + a0 + leg, 0, x, y, z);
                Box(wood, x + 1 - leg, y, z + a0, x + 1, y + leg, z + a0 + leg, 0, x, y, z);
            }
            Box(wood, x, y + leg, z, x + 1, y + 0.3125, z + 1, nf, x, y, z);   // деревянная рама
            Box(wool, x, y + 0.3125, z, x + 1, y + 0.5625, z + 1, nf, x, y, z); // матрас

            if (head)
            {
                // подушка поверх матраса
                float fx = x, fy = y + 0.5625f + 0.002f, fz = z, p = 0.08f;
                FaceF(63, 1f, 1f, fx + p, fy, fz + p, fx + p, fy, fz + 1 - p, fx + 1 - p, fy, fz + 1 - p, fx + 1 - p, fy, fz + p);
            }
        }

        // Сундук: чуть меньше клетки, сверху своя текстура, на стороне лицом к игроку - защёлка
        void EmitChest(int x, int y, int z, byte meta)
        {
            float lo = 0.0625f, hi = 0.9375f, hh = 0.875f, e = 0.002f;
            Box(117, x + lo, y, z + lo, x + hi, y + hh, z + hi, 0, x, y, z);
            float fx = x, fy = y, fz = z;
            FaceF(116, 1f, 1f, fx + lo, fy + hh + e, fz + lo, fx + lo, fy + hh + e, fz + hi, fx + hi, fy + hh + e, fz + hi, fx + hi, fy + hh + e, fz + lo);
            int f = meta & 3;
            if (f == 0) FaceF(118, 0.62f, 1f, fx + hi, fy, fz + hi + e, fx + hi, fy + hh, fz + hi + e, fx + lo, fy + hh, fz + hi + e, fx + lo, fy, fz + hi + e);
            else if (f == 1) FaceF(118, 0.75f, 1f, fx + hi + e, fy, fz + lo, fx + hi + e, fy + hh, fz + lo, fx + hi + e, fy + hh, fz + hi, fx + hi + e, fy, fz + hi);
            else if (f == 2) FaceF(118, 0.62f, 1f, fx + lo, fy, fz + lo - e, fx + lo, fy + hh, fz + lo - e, fx + hi, fy + hh, fz + lo - e, fx + hi, fy, fz + lo - e);
            else FaceF(118, 0.75f, 1f, fx + lo - e, fy, fz + hi, fx + lo - e, fy + hh, fz + hi, fx + lo - e, fy + hh, fz + lo, fx + lo - e, fy, fz + lo);
        }


        static void Vt(int tex, float x, float y, float z, float fu, float fv)
            {
                float u0 = (tex - 1) / 256f;
                GL.TexCoord2(u0 + 0.0002f + fu * (1f / 256f - 0.0004f), fv);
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

            void DrawChunks(double ex, double ez, bool trans)
            {
                double hx = Math.Sin(yaw), hz = Math.Cos(yaw);
                foreach (Chunk c in loaded)
                {
                    int list = trans ? c.List2 : c.List;
                    if (list == 0) continue;
                    double dx = c.CX * CHUNK + 8 - ex, dz = c.CZ * CHUNK + 8 - ez;
                    if (dx * hx + dz * hz < -14) continue; // чанк позади камеры
                    GL.CallList(list);
                }
            }

            // Одна грань: углы по порядку - левый нижний, левый верхний, правый верхний, правый нижний
            static void Face(int tex, float shade,
                     int ax, int ay, int az, int bx, int by, int bz,
                     int cx, int cy, int cz, int dx, int dy, int dz)
            {
                float u0 = (tex - 1) / 256f + 0.0002f, u1 = tex / 256f - 0.0002f;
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

            void DrawOutline(int bx, int by, int bz, ushort block)
            {
                GL.LineWidth(2f);
                GL.Color3(0f, 0f, 0f);
                GL.Begin(BeginMode.Lines);
            if (IsPartial(block))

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
                    if (openChest != null)
                        for (int i = 0; i < openChest.Length; i++)
                            sig = sig * 31 + openChest[i].Block * 100 + openChest[i].Count;
                    sig = sig * 31 + screen;
                    sig = sig * 31 + (int)airTimer;
                    sig = sig * 31 + (mining ? (int)(mineProgress * 20) + 1 : 0);
                    sig = sig * 31 + gameMode * 1000 + health * 10 + (hurtFlash > 0 ? 1 : 0);
                    if (screen != SCREEN_GAME)
                    {
                        sig = sig * 31 + worlds.Count * 1000 + selectedWorld * 10 + listScroll;
                        sig = sig * 31 + newName.GetHashCode() + newSeed.GetHashCode() * 7;
                        sig = sig * 31 + newMode * 16 + newType * 4 + activeField * 2 + (confirmDelete ? 1 : 0);
                        sig = sig * 31 + mouse.X * 7919 + mouse.Y;
                    }
                    sig = sig * 31 + (menuOpen ? 1 : 0);
                    sig = sig * 31 + (int)(fov * 10);
                    sig = sig * 31 + (int)(mouseSens * 10000);
                    sig = sig * 31 + renderRadius;
                    sig = sig * 31 + camLiquid;
                    sig = sig * 31 + (vsyncEnabled ? 1 : 0);
                    if (inventoryOpen || menuOpen) sig = sig * 31 + mouse.X * 7919 + mouse.Y;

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
                if (camLiquid != 0)
                    using (var tint = new SolidBrush(camLiquid == 1 ? Color.FromArgb(110, 20, 70, 170) : Color.FromArgb(150, 220, 70, 10)))
                        g.FillRectangle(tint, 0, 0, width, height);
                if (hurtFlash > 0 && screen == SCREEN_GAME)
                    using (var red = new SolidBrush(Color.FromArgb(80, 200, 20, 20)))
                        g.FillRectangle(red, 0, 0, width, height);
                if (screen != SCREEN_GAME)
                {
                    DrawWorldScreen(g);
                    return;
                }
                if (menuOpen)
                {
                    DrawMenu(g);
                    return;
                }

                if (!inventoryOpen)
                {
                    // Прицел
                    int cx = width / 2, cy = height / 2;
                    g.DrawLine(Pens.White, cx - 10, cy, cx + 10, cy);
                    g.DrawLine(Pens.White, cx, cy - 10, cx, cy + 10);
                }

                if (mining && mineProgress > 0 && !inventoryOpen)
                {
                    g.FillRectangle(Brushes.Black, width / 2 - 31, height / 2 + 16, 62, 8);
                    g.FillRectangle(Brushes.White, width / 2 - 30, height / 2 + 17, (int)(60 * Math.Min(1.0, mineProgress)), 6);
                }
                if (gameMode != SPECTATOR) DrawInventory(g);
                if (gameMode == SURVIVAL && !inventoryOpen) DrawHealth(g);

                string help = mouseCaptured
                    ? "WASD - ходить, Пробел - прыжок, Shift - бег, ЛКМ - сломать, ПКМ - поставить\n" +
                      "1-9 или колесо - выбор, E - инвентарь, C - бревно в доски, R - в начало, F11 - весь экран, Esc - отпустить мышь\n" +
                      "ПКМ по люку - открыть, Shift+ПКМ - поставить блок рядом\n" +
                      "F4 - сменить режим, в творческом двойной Пробел - полёт\n" +
                      "Режим: " + ModeNames[gameMode] + ", FPS: " + fpsShown + ", XYZ: " + (int)Math.Floor(px) + " " + (int)Math.Floor(py) + " " + (int)Math.Floor(pz)
                    : inventoryOpen
                        ? "ЛКМ - взять/положить, ПКМ - половина/по одному, Shift+клик - перенести, E - закрыть"
                        : "Кликните по окну, чтобы играть";
                g.DrawString(help, Font, Brushes.Black, 11, 11);
                g.DrawString(help, Font, Brushes.White, 10, 10);
            }
            // Полоска здоровья: 10 круглых делений над панелью, каждое - две единицы
            void DrawHealth(Graphics g)
            {
                Rectangle first = SlotRect(0);
                int d = Math.Max(14, first.Width / 3);
                for (int i = 0; i < MAX_HEALTH / 2; i++)
                {
                    var r = new Rectangle(first.Left + i * (d + 3), first.Top - d - 6, d, d);
                    using (var back = new SolidBrush(Color.FromArgb(190, 40, 40, 48)))
                        g.FillEllipse(back, r);
                    int units = health - i * 2;
                    if (units >= 2) g.FillEllipse(Brushes.Crimson, r);
                    else if (units == 1) g.FillPie(Brushes.Crimson, r, 90, 180);
                    g.DrawEllipse(Pens.White, r);
                }
                if (airTimer > 0)
                {
                    int left = (int)Math.Ceiling(15 - airTimer);
                    g.DrawString("Воздух: " + Math.Max(0, left), Font, Brushes.White, first.Left, first.Top - d - 26);
                }
            }

            // ---------- Миры: список, создание, сохранение ----------

            const int SCREEN_GAME = 0, SCREEN_LIST = 1, SCREEN_CREATE = 2;
            const int ROWS = 5;          // сколько миров видно в списке
            const int VOID_Y = 30;       // высота стартовой площадки в пустоте
            static readonly string[] TypeNames =
            {
                "Обычный", "Плоский", "Пустота",
                "Арена: Ледяной дозор (4)", "Арена: Ледяной дозор (8)",
                "Арена: Лепестковый двор (4)", "Арена: Лепестковый двор (8)",
                "Арена: Солнечные руины (4)", "Арена: Солнечные руины (8)"
            };
            const int MAP_TYPE0 = 3;     // с этого номера идут готовые арены
            bool hasSpawn;               // у арен своя точка возрождения
            double spawnX, spawnY, spawnZ;

            class WorldInfo { public string File, Name; public int Type; public DateTime Saved; }

            readonly List<WorldInfo> worlds = new List<WorldInfo>();
            int screen = SCREEN_LIST;
            int selectedWorld = -1, listScroll;
            bool confirmDelete;
            string newName = "", newSeed = "";
            int newType, activeField;
            string currentFile, currentName;
            int worldType;               // 0 обычный, 1 плоский, 2 пустота
            double autosaveTimer;

            // режимы игры
            const int SURVIVAL = 0, CREATIVE = 1, SPECTATOR = 2;
            static readonly string[] ModeNames = { "Выживание", "Творческий", "Наблюдатель" };
            const int MAX_HEALTH = 20;
            int gameMode, newMode;
            int health = MAX_HEALTH;
            bool flying;
            double lastSpace = -10;                       // когда нажимали пробел в прошлый раз (двойное нажатие - полёт)
            double fallStart, regenTimer, airTimer, lavaHurtTimer;
            double hurtFlash;                             // красная вспышка после урона

            static string SavesDir()
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CraftMain", "saves");
            }

            void RefreshWorlds()
            {
                worlds.Clear();
                selectedWorld = -1;
                listScroll = 0;
                confirmDelete = false;
                try
                {
                    Directory.CreateDirectory(SavesDir());
                    foreach (string file in Directory.GetFiles(SavesDir(), "*.cmw"))
                    {
                        var info = new WorldInfo { File = file, Saved = File.GetLastWriteTime(file) };
                        try
                        {
                            using (var fs = File.OpenRead(file))
                            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                            using (var r = new BinaryReader(gz))
                            {
                                string magic = r.ReadString();
                                if (magic != "CMW1" && magic != "CMW2" && magic != "CMW3") continue;
                                info.Name = r.ReadString();
                                r.ReadInt32();                 // зерно
                                info.Type = r.ReadInt32();
                            }
                        }
                        catch (Exception) { continue; }        // повреждённый файл не показываем
                        worlds.Add(info);
                    }
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Не удалось прочитать папку миров"); }
                worlds.Sort((x, y) => y.Saved.CompareTo(x.Saved));
                if (worlds.Count > 0) selectedWorld = 0;
            }

            // Убирает из памяти всё, что относится к прошлому миру
            void ResetWorld()
            {
                foreach (Chunk c in loaded)
                {
                    if (c.List != 0) deadLists.Add(c.List);
                    if (c.List2 != 0) deadLists.Add(c.List2);
                }
                loaded.Clear();
                Array.Clear(grid, 0, grid.Length);
                savedChunks.Clear();
                chests.Clear();
                pigs.Clear();
                foreach (Slot sl in inventory) { sl.Block = AIR; sl.Count = 0; }
                held.Count = 0;
                openChest = null;
                inventoryOpen = false;
                menuOpen = false;
                hotbar = 0;
                catalogScroll = 0;
                camLiquid = 0;
                lavaTime = 0;
                health = MAX_HEALTH;
                hasSpawn = false;
                mining = false;
                flying = false;
                gameMode = SURVIVAL;
                airTimer = 0;
                hurtFlash = 0;
                vy = 0;
                yaw = 0;
                pitch = -0.3;
                autosaveTimer = 0;
                firstFrame = true;
            }

            void EnterGame()
            {
                screen = SCREEN_GAME;
                keys.Clear();
                lastTime = clock.Elapsed.TotalSeconds;
                if (worldType < MAP_TYPE0) SpawnPigs();
                InitGenerators();
                CaptureMouse(true);
            }

            void CreateWorld()
            {
                string name = newName.Trim();
                if (name.Length == 0) name = "Новый мир";

                // имя файла: только допустимые символы и без повторов
                string safe = name;
                foreach (char ch in Path.GetInvalidFileNameChars()) safe = safe.Replace(ch, '_');
                string file = Path.Combine(SavesDir(), safe + ".cmw");
                for (int n = 2; File.Exists(file); n++) file = Path.Combine(SavesDir(), safe + " " + n + ".cmw");

                ResetWorld();
                currentFile = file;
                currentName = name;
                worldType = newType;

                int parsed;
                string text = newSeed.Trim();
                if (text.Length == 0) seed = new Random().Next(1, 1000000);
                else if (int.TryParse(text, out parsed)) seed = parsed;
                else
                {
                    seed = 17;
                    unchecked { foreach (char ch in text) seed = seed * 31 + ch; }
                }

                if (worldType >= MAP_TYPE0) BuildMap((worldType - MAP_TYPE0) / 2, (worldType - MAP_TYPE0) % 2 == 0 ? 4 : 8);
                Respawn();
                SetMode(newMode);
                if (gameMode == SURVIVAL)
                {
                    if (hasSpawn) { AddItem((ushort)(30 + TeamColors[0]), 64); AddItem(PlankBlock(0), 32); }
                    else GiveStartItems();
                    for (int t = 0; t < 5; t++) AddItem((ushort)(TOOL0 + t * 6), 1); // деревянный набор
                }
                EnterGame();
                SaveWorld();
            }

            static void WriteSlots(BinaryWriter w, Slot[] slots)
            {
                foreach (Slot sl in slots) { w.Write(sl.Block); w.Write(sl.Count); }
            }

            static void ReadSlots(BinaryReader r, Slot[] slots)
            {
                foreach (Slot sl in slots) { sl.Block = r.ReadUInt16(); sl.Count = r.ReadInt32(); }
            }

            bool SaveWorld()
            {
                if (screen != SCREEN_GAME || currentFile == null) return true;
                try
                {
                    // блок, который держим мышью, не должен пропасть
                    if (held.Count > 0) held.Count = AddItem(held.Block, held.Count);

                    var changed = new List<Chunk>(savedChunks.Values);
                    foreach (Chunk c in loaded)
                        if (c.Modified) changed.Add(c);

                    Directory.CreateDirectory(SavesDir());
                    string tmp = currentFile + ".tmp";
                    using (var fs = File.Create(tmp))
                    using (var gz = new GZipStream(fs, CompressionMode.Compress))
                    using (var w = new BinaryWriter(gz))
                    {
                        w.Write("CMW3");
                        w.Write(currentName);
                        w.Write(seed);
                        w.Write(worldType);
                        w.Write(gameMode); w.Write(health); w.Write(flying);
                        w.Write(hasSpawn); w.Write(spawnX); w.Write(spawnY); w.Write(spawnZ);
                        w.Write(px); w.Write(py); w.Write(pz);
                        w.Write(yaw); w.Write(pitch);
                        w.Write(hotbar);
                        WriteSlots(w, inventory);

                        w.Write(chests.Count);
                        foreach (KeyValuePair<string, Slot[]> pair in chests)
                        {
                            w.Write(pair.Key);
                            WriteSlots(w, pair.Value);
                        }

                        w.Write(changed.Count);
                        foreach (Chunk c in changed)
                        {
                            w.Write(c.CX); w.Write(c.CZ); w.Write(c.MaxY);
                            int count = Math.Min(WY, c.MaxY + 1) * CHUNK * CHUNK;
                            for (int i = 0; i < count; i++) w.Write(c.Data[i]);
                            w.Write(c.Meta, 0, count);
                        }
                    }
                    // сначала пишем во временный файл, чтобы не испортить прошлое сохранение
                    if (File.Exists(currentFile)) File.Replace(tmp, currentFile, null);
                    else File.Move(tmp, currentFile);
                    return true;
                }
                catch (Exception ex)
                {
                    CaptureMouse(false);
                    MessageBox.Show(ex.Message, "Не удалось сохранить мир");
                    return false;
                }
            }

            void LoadWorld(WorldInfo info)
            {
                try
                {
                    ResetWorld();
                    using (var fs = File.OpenRead(info.File))
                    using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                    using (var r = new BinaryReader(gz))
                    {
                        string magic = r.ReadString();
                        if (magic != "CMW1" && magic != "CMW2" && magic != "CMW3") throw new InvalidDataException("Это не файл мира");
                        currentName = r.ReadString();
                        seed = r.ReadInt32();
                        worldType = r.ReadInt32();
                        if (magic != "CMW1")
                        {
                            gameMode = r.ReadInt32(); health = r.ReadInt32(); flying = r.ReadBoolean();
                        }
                        else gameMode = CREATIVE;          // в старых мирах блоки брались из каталога
                        if (magic == "CMW3")
                        {
                            hasSpawn = r.ReadBoolean();
                            spawnX = r.ReadDouble(); spawnY = r.ReadDouble(); spawnZ = r.ReadDouble();
                        }
                        px = r.ReadDouble(); py = r.ReadDouble(); pz = r.ReadDouble();
                        yaw = r.ReadDouble(); pitch = r.ReadDouble();
                        hotbar = r.ReadInt32();
                        ReadSlots(r, inventory);

                        int chestCount = r.ReadInt32();
                        for (int n = 0; n < chestCount; n++)
                        {
                            string key = r.ReadString();
                            var arr = new Slot[27];
                            for (int i = 0; i < arr.Length; i++) arr[i] = new Slot();
                            ReadSlots(r, arr);
                            chests[key] = arr;
                        }

                        int chunkCount = r.ReadInt32();
                        for (int n = 0; n < chunkCount; n++)
                        {
                            var c = new Chunk();
                            c.CX = r.ReadInt32(); c.CZ = r.ReadInt32(); c.MaxY = r.ReadInt32();
                            c.Modified = true;
                            int count = Math.Min(WY, c.MaxY + 1) * CHUNK * CHUNK;
                            for (int i = 0; i < count; i++) c.Data[i] = r.ReadUInt16();
                            byte[] meta = r.ReadBytes(count);
                            Array.Copy(meta, c.Meta, meta.Length);
                            savedChunks[ChunkKey(c.CX, c.CZ)] = c;
                        }
                    }
                    currentFile = info.File;
                    UpdateChunks(true);
                    if (gameMode != SPECTATOR)
                        while (Collides(px, py, pz)) py++;
                    fallStart = py;
                    EnterGame();
                }
                catch (Exception ex)
                {
                    ResetWorld();
                    MessageBox.Show(ex.Message, "Не удалось загрузить мир");
                }
            }

            void ExitToMenu()
            {
                if (!SaveWorld()) return;
                CaptureMouse(false);
                ResetWorld();
                currentFile = null;
                screen = SCREEN_LIST;
                RefreshWorlds();
            }

            protected override void OnFormClosing(FormClosingEventArgs e)
            {
                if (!SaveWorld() &&
                    MessageBox.Show("Выйти без сохранения?", "Craft&Main", MessageBoxButtons.YesNo) != DialogResult.Yes)
                    e.Cancel = true;
                base.OnFormClosing(e);
            }

            // В творческом режиме блоки не заканчиваются
            void Consume(Slot slot)
            {
                if (gameMode != CREATIVE) slot.Count--;
            }

            void SetMode(int mode)
            {
                gameMode = mode;
                flying = mode == SPECTATOR;
                if (mode != SPECTATOR)
                    while (Collides(px, py, pz)) py++;    // после наблюдателя можно оказаться внутри камня
                vy = 0;
                fallStart = py;
                airTimer = 0;
                catalogScroll = 0;
            }

            void Hurt(int amount)
            {
                if (gameMode != SURVIVAL || amount <= 0) return;
                health -= amount;
                hurtFlash = 0.35;
                regenTimer = 0;
                if (health > 0) return;
                health = MAX_HEALTH;                      // погибли: возрождаемся с вещами
                airTimer = 0;
                Respawn();
            }

            // Плоский мир и пустота
            void FillSimpleChunk(Chunk c)
            {
                for (int lz = 0; lz < CHUNK; lz++)
                    for (int lx = 0; lx < CHUNK; lx++)
                    {
                        int x = c.CX * CHUNK + lx, z = c.CZ * CHUNK + lz;
                        if (worldType == 1)
                        {
                            // бедрок, 3 слоя земли, слой травы
                            for (int y = 0; y <= 4; y++)
                                c.Data[(y * CHUNK + lz) * CHUNK + lx] = y == 0 ? BEDROCK : y == 4 ? GRASS : DIRT;
                            c.MaxY = 4;
                        }
                        else if (worldType == 2 && Math.Abs(x) <= 3 && Math.Abs(z) <= 3)
                        {
                            c.Data[((VOID_Y - 1) * CHUNK + lz) * CHUNK + lx] = DIRT;
                            c.Data[(VOID_Y * CHUNK + lz) * CHUNK + lx] = GRASS;
                            c.MaxY = VOID_Y;
                        }
                    }
            }

            // ---------- Арены для игры в кровати ----------
            // Постройка идёт в "своих" координатах: u - вбок, v - вперёд (к центру карты), rot - поворот.

            static readonly int[] TeamColors = { 14, 11, 13, 4, 9, 0, 6, 10 }; // цвета шерсти команд
            static readonly int[] RotAdd = { 2, 3, 0, 1 };
            const int MAP_Y = 30;
            int mapX, mapZ, mapRot, mapTheme;   // 0 снег, 1 сад, 2 пустыня

            void Set(int u, int y, int v, ushort b, int meta)
            {
                int x, z;
                if (mapRot == 0) { x = mapX - u; z = mapZ - v; }
                else if (mapRot == 1) { x = mapX - v; z = mapZ + u; }
                else if (mapRot == 2) { x = mapX + u; z = mapZ + v; }
                else { x = mapX + v; z = mapZ - u; }
                if (y < 0 || y >= WY) return;

                long key = ChunkKey(x >> 4, z >> 4);
                Chunk c;
                if (!savedChunks.TryGetValue(key, out c))
                {
                    c = new Chunk { CX = x >> 4, CZ = z >> 4, Modified = true };
                    savedChunks[key] = c;
                }
                int i = (y * CHUNK + (z & 15)) * CHUNK + (x & 15);
                c.Data[i] = b;
                c.Meta[i] = (byte)meta;
                if (b != AIR && y > c.MaxY) c.MaxY = y;
            }

            void Set(int u, int y, int v, ushort b) { Set(u, y, v, b, 0); }

            // направление в своих координатах (0 вперёд, 1 вбок +u, 2 назад, 3 вбок -u) -> в мире
            int Dir(int local) { return (local + RotAdd[mapRot]) % 4; }

            void Box3(int u1, int y1, int v1, int u2, int y2, int v2, ushort b)
            {
                for (int y = y1; y <= y2; y++)
                    for (int u = u1; u <= u2; u++)
                        for (int v = v1; v <= v2; v++) Set(u, y, v, b);
            }

            ushort Rock(int u, int y, int v)
            {
                int r = (Hash(u * 31 + y, v * 17 - y, 901) & 0x7FFF) % 10;
                if (mapTheme == 0) return r < 5 ? STONE : r < 8 ? ANDESITE : (ushort)142;
                if (mapTheme == 1) return r < 5 ? STONE : r < 8 ? (ushort)142 : MOSSY;
                if (y % 4 == 1) return (ushort)(TERRA0 + 1);
                return r < 6 ? (ushort)146 : SANDBRICK;
            }

            // Парящий остров: ровный верх и сужающийся книзу неровный низ
            void Island(int ru, int rv, int depth)
            {
                ushort top = mapTheme == 0 ? SNOW : mapTheme == 1 ? GRASS : SAND;
                ushort sub = mapTheme == 2 ? SAND : DIRT;
                for (int d = 0; d <= depth; d++)
                {
                    double f = 1.0 - Math.Pow((double)d / (depth + 1), 1.6);
                    for (int u = -ru - 1; u <= ru + 1; u++)
                        for (int v = -rv - 1; v <= rv + 1; v++)
                        {
                            double a = u / (ru * f), b = v / (rv * f);
                            double noise = ((Hash(u, v, 777 + d / 2) & 1023) / 1023.0 - 0.5) * 0.22;
                            if (a * a + b * b > 1.0 + noise) continue;
                            ushort block = d == 0 ? top : d <= 2 ? sub : Rock(u, d, v);
                            Set(u, MAP_Y - d, v, block);
                            // сосульки и выступы снизу
                            if (d == depth - 2 && (Hash(u, v, 55) & 15) == 0)
                                for (int k = 1; k <= 3; k++) Set(u, MAP_Y - d - k, v, Rock(u, d + k, v));
                        }
                }
            }

            void Tree(int u, int v, int wood, int height, bool pine)
            {
                int y0 = MAP_Y + 1;
                ushort leaf = LeafBlock(wood);
                if (pine)
                {
                    for (int layer = 0; layer < height - 1; layer++)
                    {
                        int r = layer == 0 ? 0 : (layer % 2 == 0 ? 2 : 1);
                        for (int du = -r; du <= r; du++)
                            for (int dv = -r; dv <= r; dv++)
                                if (Math.Abs(du) + Math.Abs(dv) <= r + 1) Set(u + du, y0 + height - layer, v + dv, leaf);
                    }
                }
                else
                {
                    for (int dy = -2; dy <= 2; dy++)
                        for (int du = -3; du <= 3; du++)
                            for (int dv = -3; dv <= 3; dv++)
                                if ((du * du + dv * dv) / 8.0 + dy * dy / 4.0 <= 1.0 && (Hash(u + du, v + dv, dy + 33) & 7) != 0)
                                    Set(u + du, y0 + height + dy, v + dv, leaf);
                }
                for (int y = 0; y < height; y++) Set(u, y0 + y, v, LogBlock(wood));
            }

            // Остров команды: кровать под навесом, дом с генераторами, сундук и флаги
            void TeamIsland(int color)
            {
                ushort wool = (ushort)(30 + color);
                ushort terra = (ushort)(TERRA0 + color);
                ushort glass = (ushort)(STAINED0 + color);
                int wood = mapTheme == 0 ? 1 : mapTheme == 1 ? 5 : 3;
                ushort plank = PlankBlock(wood);
                ushort fence = (ushort)(SHAPED0 + 48 + wood);
                ushort woolSlab = (ushort)(SHAPED0 + 8 + color);
                ushort woolStairs = (ushort)(SHAPED0 + 24 + 8 + color);
                int y = MAP_Y;

                Island(8, 10, 9);

                // дорожка цвета команды и площадка возрождения
                for (int v = -5; v <= 9; v++) { Set(0, y, v, terra); Set(-1, y, v, QUARTZ_BRICKS); Set(1, y, v, QUARTZ_BRICKS); }
                Box3(-2, y, -5, 2, y, -2, QUARTZ);
                Box3(-1, y, -4, 1, y, -3, terra);

                // кровать (изголовьем к центру карты) и навес над ней
                Set(0, y + 1, 2, (ushort)(BED0 + color), Dir(0));
                Set(0, y + 1, 3, (ushort)(BED0 + color), Dir(0) | 4);
                for (int su = -2; su <= 2; su += 4)
                    for (int sv = 1; sv <= 4; sv += 3)
                    {
                        Set(su, y + 1, sv, fence); Set(su, y + 2, sv, fence); Set(su, y + 3, sv, fence);
                    }
                for (int u = -2; u <= 2; u++)
                    for (int v = 1; v <= 4; v++)
                        Set(u, y + 4, v, Math.Abs(u) == 2 ? woolSlab : wool);
                Box3(-1, y + 5, 2, 1, y + 5, 3, woolSlab);

                // дом сзади: стена с окнами, столбы и двускатная крыша
                Box3(-3, y + 1, -8, 3, y + 4, -8, plank);
                Box3(-2, y + 2, -8, -1, y + 3, -8, glass);
                Box3(1, y + 2, -8, 2, y + 3, -8, glass);
                for (int su = -3; su <= 3; su += 6)
                {
                    Box3(su, y + 1, -8, su, y + 4, -8, LogBlock(wood));
                    Box3(su, y + 1, -6, su, y + 4, -6, LogBlock(wood));
                }
                for (int u = -4; u <= 4; u++)
                {
                    Set(u, y + 5, -9, woolStairs, Dir(0));
                    Set(u, y + 5, -8, wool);
                    Set(u, y + 6, -8, woolStairs, Dir(0));
                    Set(u, y + 6, -7, wool);
                    Set(u, y + 6, -6, woolStairs, Dir(2));
                    Set(u, y + 5, -6, wool);
                    Set(u, y + 5, -5, woolStairs, Dir(2));
                }
                Set(-1, y, -7, (ushort)(BLOCK0 + 1));   // генератор железа
                Set(1, y, -7, (ushort)(BLOCK0 + 2));    // генератор золота

                // сундук команды
                Set(5, y + 1, -3, CHEST, Dir(3));

                // флаги у переднего края
                for (int su = -5; su <= 5; su += 10)
                {
                    for (int k = 1; k <= 5; k++) Set(su, y + k, 6, fence);
                    int side = su < 0 ? -1 : 1;
                    Box3(Math.Min(su + side, su + 2 * side), y + 4, 6, Math.Max(su + side, su + 2 * side), y + 5, 6, wool);
                }

                if (mapTheme == 0) { Tree(-5, -2, 1, 7, true); Set(5, y + 1, 1, ICE); Set(5, y + 2, 1, ICE); }
                else if (mapTheme == 1)
                {
                    Tree(-5, -2, 5, 4, false);
                    for (int i = 0; i < 14; i++)
                    {
                        int u = 3 + (Hash(i, 1, 66) & 3), v = -1 + (Hash(i, 2, 66) & 3);
                        Set(u, y + 1, v, (ushort)(FLOWER0 + 3 + i % 3));
                    }
                }
                else
                {
                    Set(-5, y + 1, -2, CACTUS); Set(-5, y + 2, -2, CACTUS); Set(-5, y + 3, -2, CACTUS);
                    Set(-4, y + 1, 1, CACTUS); Set(5, y + 1, 1, CACTUS); Set(5, y + 2, 1, CACTUS);
                }
            }

            void DiamondIsland()
            {
                Island(5, 5, 6);
                ushort brick = mapTheme == 2 ? SANDBRICK : mapTheme == 1 ? QUARTZ_BRICKS : (ushort)145;
                Box3(-2, MAP_Y, -2, 2, MAP_Y, 2, brick);
                Set(0, MAP_Y + 1, 0, (ushort)(BLOCK0 + 4));   // генератор алмазов
                for (int su = -2; su <= 2; su += 4)
                    for (int sv = -2; sv <= 2; sv += 4)
                    {
                        Box3(su, MAP_Y + 1, sv, su, MAP_Y + 3, sv, mapTheme == 1 ? QUARTZ_PILLAR : brick);
                        Set(su, MAP_Y + 4, sv, (ushort)(STAINED0 + 3));
                    }
            }

            // Центральный остров с главной постройкой и генераторами изумрудов
            void CenterIsland(int radius)
            {
                mapX = 0; mapZ = 0; mapRot = 0;
                Island(radius, radius, 12);
                int y = MAP_Y;

                if (mapTheme == 0)
                {
                    // круглая сторожевая башня с зубцами и ледяным огнём наверху
                    for (int u = -5; u <= 5; u++)
                        for (int v = -5; v <= 5; v++)
                        {
                            double d = Math.Sqrt(u * u + v * v);
                            if (d <= 5.3) { Set(u, y, v, (ushort)145); Set(u, y + 6, v, PlankBlock(1)); }
                            if (d > 4.2 && d <= 5.3)
                            {
                                for (int k = 1; k <= 8; k++)
                                {
                                    bool door = k <= 3 && (Math.Abs(u) <= 1 || Math.Abs(v) <= 1);
                                    if (!door) Set(u, y + k, v, (Hash(u, v, k) & 7) == 0 ? CRACKED : (ushort)145);
                                }
                                if (((u + v) & 1) == 0) Set(u, y + 9, v, (ushort)145);
                            }
                        }
                    Box3(-1, y + 7, -1, 1, y + 7, 1, SMOOTH_STONE);
                    Box3(0, y + 8, 0, 0, y + 11, 0, ICE);
                }
                else if (mapTheme == 1)
                {
                    // трёхъярусная пагода из кварца с крышами цвета сакуры
                    for (int tier = 0; tier < 3; tier++)
                    {
                        int half = 5 - tier, floor = y + tier * 5;
                        Box3(-half, floor, -half, half, floor, half, tier == 0 ? QUARTZ : PlankBlock(5));
                        for (int su = -1; su <= 1; su += 2)
                            for (int sv = -1; sv <= 1; sv += 2)
                                Box3(su * (half - 1), floor + 1, sv * (half - 1), su * (half - 1), floor + 4, sv * (half - 1), QUARTZ_PILLAR);
                        int roof = half + 1;
                        for (int rot = 0; rot < 4; rot++)
                        {
                            mapRot = rot;
                            for (int u = -roof; u <= roof; u++)
                                Set(u, floor + 4, roof, (ushort)(SHAPED0 + 24 + 5), Dir(2));
                        }
                        mapRot = 0;
                    }
                    Box3(-2, y + 15, -2, 2, y + 15, 2, PlankBlock(6));
                    Set(0, y + 16, 0, (ushort)(BLOCK0 + 2));
                }
                else
                {
                    // ступенчатая пирамида с золотой вершиной
                    for (int level = 0; level < 5; level++)
                    {
                        int half = 9 - level * 2;
                        Box3(-half, y + 1 + level, -half, half, y + 1 + level, half, level % 2 == 0 ? SANDBRICK : (ushort)146);
                        for (int rot = 0; rot < 4; rot++)
                        {
                            mapRot = rot;
                            for (int u = -1; u <= 1; u++)
                                Set(u, y + 1 + level, half + 1, (ushort)(STONE0 + 32 + 13), Dir(2));
                        }
                        mapRot = 0;
                    }
                    Set(0, y + 6, 0, (ushort)(BLOCK0 + 2));
                }

                // то, что повторяется с четырёх сторон
                for (int rot = 0; rot < 4; rot++)
                {
                    mapRot = rot;
                    Set(0, y, radius - 4, (ushort)(BLOCK0 + 3));       // генератор изумрудов
                    int q = (int)(radius * 0.55);
                    if (mapTheme == 0) Tree(q, q, 1, 8, true);
                    else if (mapTheme == 1)
                    {
                        Tree(q, q, 5, 5, false);
                        for (int u = -2; u <= 2; u++)
                            for (int v = 7; v <= 9; v++)
                                if (radius > 14 || v < 8) Set(u + 5, y, v, WATER);
                    }
                    else
                    {
                        // разрушенная арка
                        Box3(-3, y + 1, radius - 2, -3, y + 5, radius - 2, SANDBRICK);
                        Box3(3, y + 1, radius - 2, 3, y + 3, radius - 2, SANDBRICK);
                        Box3(-2, y + 5, radius - 2, 1, y + 5, radius - 2, (ushort)146);
                        Set(q, y + 1, q, CACTUS); Set(q, y + 2, q, CACTUS);
                    }
                }
                mapRot = 0;
            }

            void BuildMap(int theme, int teams)
            {
                mapTheme = theme;
                int far = teams == 4 ? 46 : 58;
                int side = 19;

                CenterIsland(teams == 4 ? 14 : 18);

                for (int t = 0; t < teams; t++)
                {
                    mapRot = teams == 4 ? t : t / 2;
                    int off = teams == 4 ? 0 : (t % 2 == 0 ? -side : side);
                    if (mapRot == 0) { mapX = off; mapZ = far; }
                    else if (mapRot == 1) { mapX = far; mapZ = off; }
                    else if (mapRot == 2) { mapX = off; mapZ = -far; }
                    else { mapX = -far; mapZ = off; }
                    TeamIsland(TeamColors[t]);

                    // в сундуке запас блоков
                    int cx = mapRot == 0 ? mapX - 5 : mapRot == 1 ? mapX + 3 : mapRot == 2 ? mapX + 5 : mapX - 3;
                    int cz = mapRot == 0 ? mapZ + 3 : mapRot == 1 ? mapZ + 5 : mapRot == 2 ? mapZ - 3 : mapZ - 5;
                    var arr = new Slot[27];
                    for (int i = 0; i < arr.Length; i++) arr[i] = new Slot();
                    arr[0].Block = (ushort)(30 + TeamColors[t]); arr[0].Count = 64;
                    arr[1].Block = PlankBlock(0); arr[1].Count = 32;
                    arr[2].Block = (ushort)(STAINED0 + TeamColors[t]); arr[2].Count = 16;
                    arr[3].Block = TOOL0 + 1; arr[3].Count = 1;          // каменный меч
                    arr[4].Block = TOOL0 + 7; arr[4].Count = 1;          // каменная кирка
                    chests[ChestKey(cx, MAP_Y + 1, cz)] = arr;
                }

                int dd = teams == 4 ? 30 : 39;
                for (int t = 0; t < 4; t++)
                {
                    mapRot = t;
                    mapX = (t == 0 || t == 1) ? dd : -dd;
                    mapZ = (t == 0 || t == 3) ? dd : -dd;
                    DiamondIsland();
                }

                // игрок появляется на острове первой (красной) команды
                hasSpawn = true;
                spawnX = (teams == 4 ? 0 : -side) + 0.5;
                spawnY = MAP_Y + 1;
                spawnZ = far + 3 + 0.5;
                yaw = Math.PI;       // лицом к центру
            }

            // ---------- Экран миров ----------

            // Прямоугольники: 0..ROWS-1 строки списка (или поля), дальше четыре кнопки
            Rectangle WorldRect(int i)
            {
                int w = Math.Min(600, ClientSize.Width - 40), h = 40, gap = 8;
                int x = (ClientSize.Width - w) / 2;
                int top = Math.Max(70, (ClientSize.Height - (h + gap) * (ROWS + 2)) / 2 + 30);
                if (i < ROWS) return new Rectangle(x, top + i * (h + gap), w, h);
                int k = i - ROWS, half = (w - gap) / 2;
                return new Rectangle(x + (k % 2) * (half + gap), top + (ROWS + k / 2) * (h + gap), half, h);
            }

            void ClickWorldScreen()
            {
                if (screen == SCREEN_LIST)
                {
                    for (int i = 0; i < ROWS && listScroll + i < worlds.Count; i++)
                        if (WorldRect(i).Contains(mouse))
                        {
                            selectedWorld = listScroll + i;
                            confirmDelete = false;
                            return;
                        }
                    bool has = selectedWorld >= 0 && selectedWorld < worlds.Count;
                    if (WorldRect(ROWS).Contains(mouse)) { if (has) LoadWorld(worlds[selectedWorld]); }
                    else if (WorldRect(ROWS + 1).Contains(mouse))
                    {
                        screen = SCREEN_CREATE;
                        newName = ""; newSeed = ""; newType = 0; newMode = SURVIVAL; activeField = 0;
                    }
                    else if (WorldRect(ROWS + 2).Contains(mouse))
                    {
                        if (!has) return;
                        if (!confirmDelete) { confirmDelete = true; return; } // второй клик подтверждает
                        try { File.Delete(worlds[selectedWorld].File); }
                        catch (Exception ex) { MessageBox.Show(ex.Message, "Не удалось удалить мир"); }
                        RefreshWorlds();
                    }
                    else if (WorldRect(ROWS + 3).Contains(mouse)) Close();
                }
                else
                {
                    if (WorldRect(0).Contains(mouse)) activeField = 0;
                    else if (WorldRect(1).Contains(mouse)) activeField = 1;
                    else if (WorldRect(2).Contains(mouse)) newType = (newType + 1) % TypeNames.Length;
                    else if (WorldRect(3).Contains(mouse)) newMode = (newMode + 1) % ModeNames.Length;
                    else if (WorldRect(ROWS).Contains(mouse)) CreateWorld();
                    else if (WorldRect(ROWS + 1).Contains(mouse)) screen = SCREEN_LIST;
                }
            }

            void WorldScreenKey(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.F11) ToggleFullscreen();
                else if (screen == SCREEN_CREATE)
                {
                    if (e.KeyCode == Keys.Escape) screen = SCREEN_LIST;
                    else if (e.KeyCode == Keys.Enter) CreateWorld();
                    else if (e.KeyCode == Keys.Tab) activeField = 1 - activeField;
                }
                else if (e.KeyCode == Keys.Enter && selectedWorld >= 0 && selectedWorld < worlds.Count)
                    LoadWorld(worlds[selectedWorld]);
            }

            // Набор текста в полях «Название» и «Зерно»
            protected override void OnKeyPress(KeyPressEventArgs e)
            {
                base.OnKeyPress(e);
                if (screen != SCREEN_CREATE) return;
                string text = activeField == 0 ? newName : newSeed;
                if (e.KeyChar == '\b') { if (text.Length > 0) text = text.Substring(0, text.Length - 1); }
                else if (!char.IsControl(e.KeyChar) && text.Length < 28) text += e.KeyChar;
                if (activeField == 0) newName = text; else newSeed = text;
                e.Handled = true;
            }

            void DrawButton(Graphics g, Rectangle r, string text, bool marked)
            {
                using (var fill = new SolidBrush(marked ? Color.FromArgb(76, 145, 65) : r.Contains(mouse) ? Color.FromArgb(82, 92, 110) : Color.FromArgb(62, 70, 84)))
                using (var border = new Pen(Color.FromArgb(130, 145, 165), 2))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillRectangle(fill, r);
                    g.DrawRectangle(border, r);
                    g.DrawString(text, Font, Brushes.White, r, sf);
                }
            }

            void DrawWorldScreen(Graphics g)
            {
                using (var back = new SolidBrush(Color.FromArgb(255, 32, 40, 52)))
                    g.FillRectangle(back, ClientRectangle);

                using (var titleFont = new Font(Font.FontFamily, Font.Size + 10, FontStyle.Bold))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                    g.DrawString(screen == SCREEN_LIST ? "Craft&Main: ваши миры" : "Новый мир", titleFont, Brushes.White,
                                 new RectangleF(0, WorldRect(0).Top - 52, ClientSize.Width, 44), sf);

                if (screen == SCREEN_LIST)
                {
                    for (int i = 0; i < ROWS && listScroll + i < worlds.Count; i++)
                    {
                        WorldInfo info = worlds[listScroll + i];
                        string type = info.Type >= 0 && info.Type < TypeNames.Length ? TypeNames[info.Type] : "?";
                        DrawButton(g, WorldRect(i), info.Name + "   (" + type + ", " + info.Saved.ToString("dd.MM.yyyy HH:mm") + ")",
                                   listScroll + i == selectedWorld);
                    }
                    if (worlds.Count == 0) DrawButton(g, WorldRect(1), "Миров пока нет. Нажмите «Создать мир»", false);
                    DrawButton(g, WorldRect(ROWS), "Играть", false);
                    DrawButton(g, WorldRect(ROWS + 1), "Создать мир", false);
                    DrawButton(g, WorldRect(ROWS + 2), confirmDelete ? "Точно удалить?" : "Удалить", false);
                    DrawButton(g, WorldRect(ROWS + 3), "Выход", false);
                }
                else
                {
                    DrawButton(g, WorldRect(0), "Название: " + newName + (activeField == 0 ? "_" : ""), activeField == 0);
                    DrawButton(g, WorldRect(1), "Зерно (можно не писать): " + newSeed + (activeField == 1 ? "_" : ""), activeField == 1);
                    DrawButton(g, WorldRect(2), "Тип мира: " + TypeNames[newType], false);
                    DrawButton(g, WorldRect(3), "Режим: " + ModeNames[newMode], false);
                    DrawButton(g, WorldRect(ROWS), "Создать", false);
                    DrawButton(g, WorldRect(ROWS + 1), "Назад", false);
                }
            }

            // ---------- Инструменты ----------

            static readonly string[] ToolNames = { "меч", "кирка", "топор", "лопата", "мотыга" };
            static readonly string[] ToolMaterials = { "Дерево:", "Камень:", "Золото:", "Железо:", "Алмаз:", "Тёмный сплав:" };
            static readonly double[] ToolSpeed = { 2, 4, 12, 6, 8, 9 };
            bool mining;
            double mineProgress;
            int mineX, mineY, mineZ;

            static bool IsTool(ushort b) { return b >= TOOL0 && b < TOOL0 + 30; }
            static int ToolType(ushort b) { return (b - TOOL0) / 6; }
            static int ToolMaterial(ushort b) { return (b - TOOL0) % 6; }
            static int MaxStack(ushort b) { return IsTool(b) ? 1 : MAX_STACK; }

            static int Damage(ushort item)
            {
                if (!IsTool(item)) return 1;
                int[] sword = { 4, 5, 4, 6, 7, 8 };
                int t = ToolType(item), d = sword[ToolMaterial(item)];
                if (t == 0) return d;
                if (t == 2) return d - 1;      // топор чуть слабее меча
                return 2;
            }

            // Сколько секунд ломать блок тем, что в руке
            static double MineTime(ushort b, ushort item)
            {
                if (IsPlant(b)) return 0.05;
                if (b == 144)                   // обсидиан: своё время для каждой кирки
                {
                    // дерево 5 мин, камень 2,5 мин, золото 17 с, железо 1 мин, алмаз 5 с, тёмный сплав 4,8 с
                    double[] pick = { 300, 150, 17, 60, 5, 4.8 };
                    if (IsTool(item) && ToolType(item) == 1) return pick[ToolMaterial(item)];
                    return 27 * 60;             // рукой и другими инструментами - 27 минут
                }
                int need = 0;                   // 1 кирка, 2 топор, 3 лопата
                double time = 0.4;
                bool wood = (b >= 6 && b <= 29 && !IsLeaf(b)) || b == CHEST || (b >= SHAPED0 && b < 142 && (b - SHAPED0) % 24 < 8);
                bool soft = (b >= 30 && b <= 45) || IsBed(b) || (b >= SHAPED0 && b < 142 && (b - SHAPED0) % 24 >= 8);

                if (b == DIRT || b == GRASS || b == SAND || b == GRAVEL || b == SNOW || b == CLAY || b == FARMLAND || b == PATH)
                { need = 3; time = 0.8; }
                else if (wood) { need = 2; time = 2.5; }
                else if (soft) time = 0.8;
                else if (IsLeaf(b) || b == GLASS || IsStained(b) || b == CACTUS) time = 0.4;
                else { need = 1; time = 5; }   // камень, кирпич, руда

                if (IsTool(item))
                {
                    int t = ToolType(item);
                    if ((need == 1 && t == 1) || (need == 2 && t == 2) || (need == 3 && t == 3)) time /= ToolSpeed[ToolMaterial(item)];
                    else if (t == 0 && (soft || IsLeaf(b))) time /= 3;
                }
                return time;
            }

            void UpdateMining(double dt)
            {
                if (!mining || gameMode != SURVIVAL || !mouseCaptured || inventoryOpen) { mining = false; mineProgress = 0; return; }

                double cosP = Math.Cos(pitch);
                Hit h;
                if (!Raycast(px, py + 1.62, pz, Math.Sin(yaw) * cosP, Math.Sin(pitch), Math.Cos(yaw) * cosP, 6, out h) || h.Block == BEDROCK)
                {
                    mineProgress = 0;
                    return;
                }
                if (h.X != mineX || h.Y != mineY || h.Z != mineZ)
                {
                    mineProgress = 0;
                    mineX = h.X; mineY = h.Y; mineZ = h.Z;
                }
                Slot slot = inventory[hotbar];
                mineProgress += dt / MineTime(h.Block, slot.Count > 0 ? slot.Block : AIR);
                if (mineProgress >= 1)
                {
                    BreakBlock(h);
                    mineProgress = 0;
                }
            }

            // Убирает блок; в выживании он попадает в инвентарь (бедрок не ломается)
            void BreakBlock(Hit h)
            {
                ushort drop = (h.Block == FARMLAND || h.Block == PATH) ? DIRT : h.Block;
                if (gameMode != CREATIVE && (h.Block == BEDROCK || AddItem(drop, 1) != 0)) return;

                if (h.Block == CHEST) CollectChest(h.X, h.Y, h.Z);
                if (IsBed(h.Block))
                {
                    byte m = GetMeta(h.X, h.Y, h.Z);
                    int bdx, bdz;
                    BedStep(m & 3, out bdx, out bdz);
                    int dir = (m & 4) != 0 ? -1 : 1; // от изголовья шаг назад, от изножья - вперёд
                    SetBlock(h.X, h.Y, h.Z, AIR, 0);
                    int ox = h.X + bdx * dir, oz = h.Z + bdz * dir;
                    if (GetBlock(ox, h.Y, oz) == h.Block) SetBlock(ox, h.Y, oz, AIR, 0);
                }
                else
                {
                    SetBlock(h.X, h.Y, h.Z, AIR);
                    // трава и цветы не держатся в воздухе
                    if (IsPlant(GetBlock(h.X, h.Y + 1, h.Z))) SetBlock(h.X, h.Y + 1, h.Z, AIR);
                }
            }

            // Значки инструментов рисуются по точкам: рукоять по диагонали и своя головка у каждого вида
            static void Dot(int[,] p, int x, int y, int c)
            {
                if (x >= 0 && x < 16 && y >= 0 && y < 16) p[x, y] = c;
            }

            static Bitmap MakeToolIcon(int type, int material)
            {
                int[] colors = { Rgb(170, 128, 72), Rgb(138, 138, 142), Rgb(246, 204, 56), Rgb(220, 222, 228), Rgb(84, 222, 212), Rgb(92, 72, 84) };
                int main = colors[material], light = Shade(main, 1.25), dark = Shade(main, 0.7);
                int handle = Rgb(122, 86, 46), handleDark = Rgb(86, 58, 30);
                var p = new int[16, 16];   // 0 - пусто

                int top = type == 0 ? 4 : 11;
                for (int i = 0; i < top; i++)
                {
                    Dot(p, 2 + i, 13 - i, handle);
                    Dot(p, 3 + i, 13 - i, handleDark);
                }

                if (type == 0) // меч: гарда и клинок
                {
                    for (int i = -3; i <= 3; i++) Dot(p, 6 + i, 9 + i, dark);
                    for (int i = 0; i < 8; i++)
                    {
                        Dot(p, 6 + i, 8 - i, light);
                        Dot(p, 7 + i, 8 - i, main);
                        Dot(p, 7 + i, 9 - i, dark);
                    }
                }
                else if (type == 1) // кирка: дуга с двумя остриями
                {
                    int[] ax = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 13, 14, 14, 14 };
                    int[] ay = { 4, 3, 2, 2, 2, 2, 3, 3, 4, 5, 6, 7, 8, 9, 11 };
                    for (int i = 0; i < ax.Length; i++) { Dot(p, ax[i], ay[i], light); Dot(p, ax[i], ay[i] + 1, main); }
                }
                else if (type == 2) // топор: широкое лезвие с одной стороны
                {
                    string[] rows = { "..###..", ".#####.", "######.", "#######", "..#####", "....###", ".....#." };
                    for (int y = 0; y < rows.Length; y++)
                        for (int x = 0; x < 7; x++)
                            if (rows[y][x] == '#') Dot(p, 6 + x, 1 + y, y < 2 ? light : x < 2 ? dark : main);
                }
                else if (type == 3) // лопата: округлый совок
                {
                    string[] rows = { "..###.", ".#####", "######", "######", ".####.", "..##.." };
                    for (int y = 0; y < rows.Length; y++)
                        for (int x = 0; x < 6; x++)
                            if (rows[y][x] == '#') Dot(p, 9 + x, 1 + y, x + y < 4 ? light : x + y > 7 ? dark : main);
                }
                else // мотыга: прямая планка с загнутым краем
                {
                    for (int x = 6; x <= 13; x++) { Dot(p, x, 3, light); Dot(p, x, 4, main); }
                    for (int y = 5; y <= 7; y++) { Dot(p, 6, y, main); Dot(p, 7, y, dark); }
                }

                var bmp = new Bitmap(16, 16);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = p[x, y];
                        bool edge = c == 0 &&
                            ((x > 0 && p[x - 1, y] != 0) || (x < 15 && p[x + 1, y] != 0) ||
                             (y > 0 && p[x, y - 1] != 0) || (y < 15 && p[x, y + 1] != 0));
                        if (c != 0) bmp.SetPixel(x, y, Color.FromArgb(255, (c >> 16) & 255, (c >> 8) & 255, c & 255));
                        else bmp.SetPixel(x, y, edge ? Color.FromArgb(220, 24, 20, 20) : Color.FromArgb(0, 0, 0, 0));
                    }
                return bmp;
            }

            // ---------- Генераторы ресурсов ----------

            class Generator
            {
                public int X, Y, Z;       // блок генератора
                public ushort Block;      // какой блок должен там стоять
                public ushort Item;       // что он выдаёт
                public double Period, Timer;
                public int Pile, Max;     // сколько лежит сейчас и сколько помещается
            }
            readonly List<Generator> generators = new List<Generator>();

            // Генераторы есть только на аренах, по два на базе каждой команды
            void InitGenerators()
            {
                generators.Clear();
                if (worldType < MAP_TYPE0) return;

                int teams = (worldType - MAP_TYPE0) % 2 == 0 ? 4 : 8;
                int far = teams == 4 ? 46 : 58, side = 19;
                for (int t = 0; t < teams; t++)
                {
                    int rot = teams == 4 ? t : t / 2;
                    int off = teams == 4 ? 0 : (t % 2 == 0 ? -side : side);
                    for (int k = 0; k < 2; k++)
                    {
                        int u = k == 0 ? -1 : 1, v = -7; // те же точки, что в TeamIsland
                        int x, z;
                        if (rot == 0) { x = off - u; z = far - v; }
                        else if (rot == 1) { x = far - v; z = off + u; }
                        else if (rot == 2) { x = off + u; z = -far + v; }
                        else { x = -far + v; z = off - u; }

                        generators.Add(new Generator
                        {
                            X = x, Y = MAP_Y, Z = z,
                            Block = (ushort)(BLOCK0 + 1 + k),
                            Item = k == 0 ? IRON_ITEM : GOLD_ITEM,
                            Period = k == 0 ? 1.0 : 5.0,   // железо раз в секунду, золото раз в 5 секунд
                            Max = k == 0 ? 48 : 16
                        });
                    }
                }
            }

            void UpdateGenerators(double dt)
            {
                foreach (Generator gen in generators)
                {
                    // сломанный генератор не работает
                    if (GetChunk(gen.X, gen.Z) != null && GetBlock(gen.X, gen.Y, gen.Z) != gen.Block) { gen.Pile = 0; continue; }

                    gen.Timer += dt;
                    while (gen.Timer >= gen.Period)
                    {
                        gen.Timer -= gen.Period;
                        if (gen.Pile < gen.Max) gen.Pile++;
                    }

                    // игрок подбирает ресурсы, подойдя вплотную
                    if (gen.Pile == 0 || gameMode == SPECTATOR) continue;
                    double dx = px - (gen.X + 0.5), dz = pz - (gen.Z + 0.5), dy = py - (gen.Y + 1);
                    if (dx * dx + dz * dz < 1.7 && Math.Abs(dy) < 1.6)
                        gen.Pile = AddItem(gen.Item, gen.Pile);
                }
            }

            // Лежащие ресурсы: маленькие покачивающиеся брусочки (чем больше стопка, тем их больше)
            void DrawDrops()
            {
                double time = clock.Elapsed.TotalSeconds;
                foreach (Generator gen in generators)
                {
                    int shown = Math.Min(3, gen.Pile);
                    for (int i = 0; i < shown; i++)
                    {
                        double x = gen.X + 0.5 + (i - 1) * 0.18, z = gen.Z + 0.5 + (i % 2) * 0.16;
                        double y = gen.Y + 1.2 + Math.Sin(time * 3 + i) * 0.07;
                        var box = new PigBox(x - 0.12, y, z - 0.08, x + 0.12, y + 0.1, z + 0.08, 0);
                        if (gen.Item == IRON_ITEM) DrawBox(box, 220, 222, 228);
                        else DrawBox(box, 250, 206, 60);
                    }
                }
            }

            // Значок слитка: брусок с бликом и тёмным краем
            static Bitmap MakeIngotIcon(int color)
            {
                var bmp = new Bitmap(16, 16);
                for (int y = 4; y <= 11; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int left = Math.Max(1, 6 - (y - 4)), right = Math.Min(14, 15 - Math.Max(0, 7 - (y - 4)));
                        if (x < left || x > right) continue;
                        bool edge = y == 4 || y == 11 || x == left || x == right;
                        int c = edge ? Shade(color, 0.45) : y <= 6 ? Shade(color, 1.12) : y >= 9 ? Shade(color, 0.78) : color;
                        bmp.SetPixel(x, y, Color.FromArgb(255, (c >> 16) & 255, (c >> 8) & 255, c & 255));
                    }
                return bmp;
            }

            // ---------- Меню паузы и настроек ----------

            Rectangle[] GetMenuRects()
            {
                int w = 340, h = 38, gap = 12;
                int x = (ClientSize.Width - w) / 2;
                int y0 = (ClientSize.Height - (h + gap) * 7) / 2 + 15;
                var rects = new Rectangle[7];
                for (int i = 0; i < 7; i++) rects[i] = new Rectangle(x, y0 + i * (h + gap), w, h);
                return rects;
                // 0: FOV, 1: Чувствительность, 2: Дальность, 3: VSync, 4: Продолжить, 5: Выйти
            }

            void UpdateSlider(int mx)
            {
                Rectangle r = GetMenuRects()[0];
                double t = Math.Max(0.0, Math.Min(1.0, (double)(mx - r.Left) / r.Width));
                if (draggingSlider == 0) fov = Math.Round(50 + t * 60);                       // 50..110
                else if (draggingSlider == 1) mouseSens = 0.001 + Math.Round(t * 70) * 0.0001; // 0.001..0.008
                else if (draggingSlider == 2) renderRadius = 2 + (int)Math.Round(t * 6);       // 2..8
            }

            void ClickMenu(MouseButtons button)
            {
                if (button != MouseButtons.Left) return;
                Rectangle[] r = GetMenuRects();

                for (int i = 0; i < 3; i++)
                {
                    if (r[i].Contains(mouse))
                    {
                        draggingSlider = i;
                        UpdateSlider(mouse.X);
                        return;
                    }
                }
                if (r[3].Contains(mouse))
                {
                    vsyncEnabled = !vsyncEnabled;
                    if (glReady) glc.VSync = vsyncEnabled;
                }
                else if (r[4].Contains(mouse))
                {
                    SetMode((gameMode + 1) % ModeNames.Length);
                }
                else if (r[5].Contains(mouse))
                {
                    menuOpen = false;
                    CaptureMouse(true);
                }
                else if (r[6].Contains(mouse))
                {
                    ExitToMenu();
                }
            }

            void DrawMenu(Graphics g)
            {
                using (var shade = new SolidBrush(Color.FromArgb(145, 0, 0, 0)))
                    g.FillRectangle(shade, ClientRectangle);

                Rectangle[] r = GetMenuRects();
                var panel = Rectangle.FromLTRB(r[0].Left - 20, r[0].Top - 48, r[0].Right + 20, r[6].Bottom + 20);

                using (var back = new SolidBrush(Color.FromArgb(235, 38, 44, 54)))
                using (var btn = new SolidBrush(Color.FromArgb(255, 62, 70, 84)))
                using (var hover = new SolidBrush(Color.FromArgb(255, 82, 92, 110)))
                using (var fill = new SolidBrush(Color.FromArgb(255, 76, 145, 65)))
                using (var border = new Pen(Color.FromArgb(130, 145, 165), 2))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillRectangle(back, panel);
                    g.DrawRectangle(Pens.Black, panel);

                    using (var titleFont = new Font(Font.FontFamily, Font.Size + 3, FontStyle.Bold))
                        g.DrawString("МЕНЮ ИГРЫ", titleFont, Brushes.White, new Rectangle(panel.Left, panel.Top + 10, panel.Width, 30), sf);

                    string[] labels =
                    {
                        $"Поле зрения (FOV): {fov:0}°",
                        $"Чувствительность мыши: {(int)Math.Round((mouseSens - 0.001) / 0.007 * 100)}%",
                        $"Дальность прорисовки: {renderRadius} чанков",
                        $"Вертикальная синхронизация: {(vsyncEnabled ? "Вкл" : "Выкл")}",
                        "Режим: " + ModeNames[gameMode],
                        "Продолжить игру",
                        "Сохранить и выйти в меню"
                    };

                    double[] progress =
                    {
                        (fov - 50.0) / 60.0,
                        (mouseSens - 0.001) / 0.007,
                        (renderRadius - 2.0) / 6.0
                    };

                    for (int i = 0; i < 7; i++)
                    {
                        bool isHover = r[i].Contains(mouse) || draggingSlider == i;
                        g.FillRectangle(isHover ? hover : btn, r[i]);

                        if (i < 3)
                        {
                            int fw = (int)(r[i].Width * Math.Max(0, Math.Min(1, progress[i])));
                            if (fw > 0) g.FillRectangle(fill, r[i].X, r[i].Y, fw, r[i].Height);
                        }

                        g.DrawRectangle(border, r[i]);
                        g.DrawString(labels[i], Font, Brushes.Black, new Rectangle(r[i].X + 1, r[i].Y + 1, r[i].Width, r[i].Height), sf);
                        g.DrawString(labels[i], Font, Brushes.White, r[i], sf);
                    }
                }
            }

            // ---------- Инвентарь ----------

            void InitInventory()
            {
                for (int i = 0; i < inventory.Length; i++) inventory[i] = new Slot();
                // стартовые блоки выдаются в GiveStartItems при создании мира
                BuildIcons();
            }

            void GiveStartItems()
            {
                AddItem(GRASS, 16);
                AddItem(DIRT, 32);
                AddItem(STONE, 16);
                for (int w = 0; w < 8; w++)
                {
                    AddItem(LogBlock(w), 16);
                    AddItem(PlankBlock(w), 16);
                }

            }

            void BuildIcons()
            {
                for (int block = 1; block <= LAST_BLOCK; block++)
                {
                    if (block == 4 || IsShaped((ushort)block)) continue;
                    int top, side, bottom;
                    BlockTextures(block, out top, out side, out bottom);
                    icons[block] = new[] { MakeFace(top, 1.0), MakeFace(side, 0.75), MakeFace(side, 0.55) };
                }
                // у полублоков, ступеней, заборов и люков те же цвета, что у доски или шерсти, из которой они сделаны
                for (int id = SHAPED0; id < SHAPED0 + 96; id++) icons[id] = icons[MaterialBase((id - SHAPED0) % 24)];
                for (int sh = 0; sh < 3; sh++)
                    for (int m = 0; m < STONE_MATS; m++) icons[STONE0 + sh * 32 + m] = icons[StoneBase[m]];
                for (int t = 0; t < 5; t++)
                    for (int m = 0; m < 6; m++)
                    {
                        Bitmap icon = MakeToolIcon(t, m);
                        icons[TOOL0 + t * 6 + m] = new[] { icon, icon, icon };
                    }
                Bitmap iron = MakeIngotIcon(Rgb(216, 218, 224)), gold = MakeIngotIcon(Rgb(246, 204, 56));
                icons[IRON_ITEM] = new[] { iron, iron, iron };
                icons[GOLD_ITEM] = new[] { gold, gold, gold };
            }
    

            Bitmap MakeFace(int tex, double light)
            {
                var bmp = new Bitmap(16, 16);
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int c = textures[tex][y * 16 + x];
                        if (c == -1) { bmp.SetPixel(x, y, Color.FromArgb(0, 0, 0, 0)); continue; }
                        bmp.SetPixel(x, y, Color.FromArgb(
                            (int)(((c >> 16) & 255) * light),
                            (int)(((c >> 8) & 255) * light),
                            (int)((c & 255) * light)));
                    }
                return bmp;
            }

            // Кладёт блоки в инвентарь и возвращает, сколько не поместилось
            int AddItem(ushort block, int count)
            {
                count = AddToRange(block, count, 0, 36, false); // сначала в начатые стопки
                return AddToRange(block, count, 0, 36, true);   // потом в пустые ячейки
            }

            int AddToRange(ushort block, int count, int from, int to, bool empty)
            {
                for (int i = from; i < to && count > 0; i++)
                {
                    Slot slot = inventory[i];
                    if (empty ? slot.Count != 0 : slot.Count == 0 || slot.Block != block) continue;

                    int n = Math.Min(count, MaxStack(block) - slot.Count);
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

            static readonly ushort[] CatalogBlocks = BuildCatalog();
            bool drawCount = true;
            int catalogScroll; // на сколько рядов прокручен каталог

            static ushort[] BuildCatalog()
            {
                var list = new List<ushort> { GRASS, DIRT, STONE };
                for (int b = 6; b <= 45; b++) list.Add((ushort)b);
                for (int b = SHAPED0; b < SHAPED0 + 96; b++) list.Add((ushort)b); // полублоки, ступени, заборы, люки
                for (ushort b = 142; b <= LAST_BLOCK; b++) { if (b == 151) continue; list.Add(b); } // старая кровать 151 в каталоге не нужна
                for (int sh = 0; sh < 3; sh++)
                    for (int m = 0; m < STONE_MATS; m++) list.Add((ushort)(STONE0 + sh * 32 + m)); // из камня и кварца
                for (int i = 0; i < 30; i++) list.Insert(i, (ushort)(TOOL0 + i)); // инструменты в начале каталога
                list.Insert(30, IRON_ITEM);
                list.Insert(31, GOLD_ITEM);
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
                    g.DrawString(openChest != null ? "Сундук: ЛКМ - стопка, ПКМ - половина, Shift + клик - перенести" : gameMode != CREATIVE ? "" : "Блоки: ЛКМ - стопка, ПКМ - один, колесо - прокрутка, клик с блоком в руке - выбросить", Font, Brushes.White, panel.Left + 10, panel.Top + 10);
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
                        if (openChest != null)
                        {
                            for (int i = 0; i < 27; i++)
                            {
                                Rectangle r = CatalogRect(i);
                                g.FillRectangle(cell, r);
                                if (r.Contains(mouse)) g.FillRectangle(hover, r);
                                g.DrawRectangle(border, r);
                                DrawStack(g, openChest[i], r);
                            }
                        }
                        var icon = new Slot { Count = 1 };
                        drawCount = false;
                        for (int i = 0; i < 45; i++)
                        {
                            int idx = catalogScroll * 9 + i;
                            if (idx >= CatalogBlocks.Length || openChest != null || gameMode != CREATIVE) break;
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
                        if (openChest == null && gameMode == CREATIVE && CatalogRect(i).Contains(mouse)) label = BlockName(CatalogBlocks[catalogScroll * 9 + i]);
                    if (openChest != null)
                        for (int i = 0; i < 27; i++)
                            if (openChest[i].Count > 0 && CatalogRect(i).Contains(mouse)) label = BlockName(openChest[i].Block);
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

                if (!drawCount || IsTool(slot.Block)) return;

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

        static void DrawIcon(Graphics g, ushort block, Bitmap[] faces, float x, float y, float s)
        {
            if (IsBed(block))
            {
                DrawIsoBox(g, faces, x, y, s, 0, 1, 0, 1, 0.19, 0.56);
                return;
            }
            if (block >= TOOL0)          // инструменты и ресурсы - плоские значки
            {
                g.DrawImage(faces[0], x - s * 0.08f, y - s * 0.08f, s * 1.16f, s * 1.16f);
                return;
            }
            if (IsPlant(block))
            {
                g.DrawImage(faces[0], x + s * 0.08f, y + s * 0.04f, s * 0.84f, s * 0.84f); // трава и цветы - плоская картинка
                return;
            }
            if (!IsShaped(block))
            {
                DrawIsoBox(g, faces, x, y, s, 0, 1, 0, 1, 0, 1);
                return;
            }

            switch (ShapeOf(block))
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
                    case 4: // стена
                        DrawIsoBox(g, faces, x, y, s, 0, 0.25, 0.3125, 0.6875, 0, 0.875);
                        DrawIsoBox(g, faces, x, y, s, 0.25, 0.75, 0.25, 0.75, 0, 1);
                        DrawIsoBox(g, faces, x, y, s, 0.75, 1, 0.3125, 0.6875, 0, 0.875);
                        break;
                    default: // люк
                        DrawIsoBox(g, faces, x, y, s, 0, 1, 0, 1, 0, 0.1875);
                        break;
                }
            }

            void ClickInventory(MouseButtons button)
            {
                if (button != MouseButtons.Left && button != MouseButtons.Right) return;

                if (openChest != null)
                {
                    for (int i = 0; i < 27; i++)
                    {
                        if (!CatalogRect(i).Contains(mouse)) continue;
                        Slot cs = openChest[i];
                        if ((ModifierKeys & Keys.Shift) != 0 && held.Count == 0)
                        {
                            // из сундука в инвентарь
                            if (cs.Count == 0) return;
                            int rest = AddToRange(cs.Block, cs.Count, 0, 36, false);
                            cs.Count = AddToRange(cs.Block, rest, 0, 36, true);
                        }
                        else SlotClick(cs, button);
                        return;
                    }
                }

                for (int i = 0; i < 45 && catalogScroll * 9 + i < CatalogBlocks.Length; i++)
                {
                    if (openChest != null || gameMode != CREATIVE || !CatalogRect(i).Contains(mouse)) continue;
                    if (held.Count > 0) held.Count = 0; // блок в руке выбрасываем
                    else
                    {
                        held.Block = CatalogBlocks[catalogScroll * 9 + i];
                        held.Count = button == MouseButtons.Left ? MaxStack(held.Block) : 1;
                    }
                    return;
                }

                for (int i = 0; i < 36; i++)
                {
                    if (!SlotRect(i).Contains(mouse)) continue;
                    Slot slot = inventory[i];

                    if ((ModifierKeys & Keys.Shift) != 0 && held.Count == 0)
                    {
                        // быстрый перенос между панелью и рюкзаком (или в сундук, если он открыт)
                        if (slot.Count == 0) return;
                        if (openChest != null)
                        {
                            int r2 = AddToSlotArray(openChest, slot.Block, slot.Count, false);
                            slot.Count = AddToSlotArray(openChest, slot.Block, r2, true);
                            return;
                        }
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
                        n = Math.Min(n, MaxStack(held.Block) - slot.Count);
                        slot.Block = held.Block;
                        slot.Count += n;
                        held.Count -= n;
                    }
                    else
                    {
                        // в ячейке другой блок - меняем местами
                        ushort block = slot.Block;
                        int count = slot.Count;
                        slot.Block = held.Block;
                        slot.Count = held.Count;
                        held.Block = block;
                        held.Count = count;
                    }
                    return;
                }
            }

            static string ChestKey(int x, int y, int z) { return x + "," + y + "," + z; }

            void OpenChest(int x, int y, int z)
            {
                string k = ChestKey(x, y, z);
                Slot[] arr;
                if (!chests.TryGetValue(k, out arr))
                {
                    arr = new Slot[27];
                    for (int i = 0; i < arr.Length; i++) arr[i] = new Slot();
                    chests[k] = arr;
                }
                openChest = arr;
                if (!inventoryOpen) ToggleInventory();
            }

            // Сломанный сундук отдаёт всё содержимое игроку
            void CollectChest(int x, int y, int z)
            {
                string k = ChestKey(x, y, z);
                Slot[] arr;
                if (!chests.TryGetValue(k, out arr)) return;
                foreach (Slot sl in arr)
                    if (sl.Count > 0) AddItem(sl.Block, sl.Count);
                chests.Remove(k);
            }

            int AddToSlotArray(Slot[] arr, ushort block, int count, bool empty)
            {
                for (int i = 0; i < arr.Length && count > 0; i++)
                {
                    Slot slot = arr[i];
                    if (empty ? slot.Count != 0 : slot.Count == 0 || slot.Block != block) continue;

                    int n = Math.Min(count, MaxStack(block) - slot.Count);
                    slot.Block = block;
                    slot.Count += n;
                    count -= n;
                }
                return count;
            }

            // Обычный клик по ячейке: взять, положить или поменять местами
            void SlotClick(Slot slot, MouseButtons button)
            {
                if (held.Count == 0)
                {
                    int n = button == MouseButtons.Left ? slot.Count : (slot.Count + 1) / 2;
                    held.Block = slot.Block;
                    held.Count = n;
                    slot.Count -= n;
                }
                else if (slot.Count == 0 || slot.Block == held.Block)
                {
                    int n = button == MouseButtons.Left ? held.Count : 1;
                    n = Math.Min(n, MaxStack(held.Block) - slot.Count);
                    slot.Block = held.Block;
                    slot.Count += n;
                    held.Count -= n;
                }
                else
                {
                    ushort block = slot.Block;
                    int count = slot.Count;
                    slot.Block = held.Block;
                    slot.Count = held.Count;
                    held.Block = block;
                    held.Count = count;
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
                    openChest = null;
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
                if (hasSpawn)
                {
                    px = spawnX; py = spawnY; pz = spawnZ;
                    UpdateChunks(true);
                    int bx = (int)Math.Floor(px), by = (int)Math.Floor(py) - 1, bz = (int)Math.Floor(pz);
                    if (GetBlock(bx, by, bz) == AIR) SetBlock(bx, by, bz, QUARTZ); // опору сломали - ставим заново
                    while (Collides(px, py, pz)) py++;
                    fallStart = py;
                    return;
                }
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
                if (worldType == 2 && !found && py >= WY)
                {
                    SetBlock(0, VOID_Y, 0, GRASS); // площадку сломали - ставим опорный блок заново
                    py = VOID_Y + 1;
                }
                while (Collides(px, py, pz)) py++; // если в начале что-то построено, встаём сверху
                fallStart = py;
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

                int pbx = (int)Math.Floor(px), pbz = (int)Math.Floor(pz);
                ushort lq1 = GetBlock(pbx, (int)Math.Floor(py + 0.2), pbz), lq2 = GetBlock(pbx, (int)Math.Floor(py + 1.0), pbz);
                bool inLava = lq1 == LAVA || lq2 == LAVA;
                bool swim = inLava || lq1 == WATER || lq2 == WATER;

                double len = Math.Sqrt(mx * mx + mz * mz);
                if (flying) { FlyStep(dt, mx, mz, len); return; }
                if (len > 0)
                {
                    double speed = keys.Contains(Keys.ShiftKey) ? 7 : 4.3;
                    if (swim) speed *= inLava ? 0.3 : 0.55;
                    mx = mx / len * speed * dt;
                    mz = mz / len * speed * dt;
                    // препятствие не выше полублока - просто поднимаемся на него
                    if (!Collides(px + mx, py, pz)) px += mx;
                    else if ((onGround || swim) && !Collides(px + mx, py + 0.55, pz)) { px += mx; py += 0.55; }
                    if (!Collides(px, py, pz + mz)) pz += mz;
                    else if ((onGround || swim) && !Collides(px, py + 0.55, pz + mz)) { pz += mz; py += 0.55; }
                }

                if (swim)
                {
                    // в воде и лаве: медленное падение, пробел - плыть вверх
                    vy -= (inLava ? 5 : 7) * dt;
                    double sink = inLava ? -1.2 : -2.5;
                    if (vy < sink) vy = sink;
                    if (keys.Contains(Keys.Space))
                    {
                        vy += 22 * dt;
                        double rise = inLava ? 1.8 : 3.4;
                        if (vy > rise) vy = rise;
                    }
                }
                else
                {
                    if (onGround && keys.Contains(Keys.Space)) vy = 8;
                    vy = Math.Max(vy - 25 * dt, -20);
                }
                if (inLava)
                {
                    lavaTime -= dt;
                    if (lavaTime <= 0) { lavaTime = 0.5; Hurt(4); } // лава жжёт каждые полсекунды
                }
                else lavaTime = 0;

                // дыхание под водой: через 15 секунд начинается урон
                if (GetBlock(pbx, (int)Math.Floor(py + 1.62), pbz) == WATER && gameMode == SURVIVAL)
                {
                    airTimer += dt;
                    if (airTimer > 15) { airTimer = 14; Hurt(2); }
                }
                else airTimer = 0;

                // здоровье понемногу восстанавливается
                if (health < MAX_HEALTH)
                {
                    regenTimer += dt;
                    if (regenTimer > 4) { regenTimer = 0; health++; }
                }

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

                // урон от падения: первые 3 блока высоты безопасны, вода смягчает
                if (swim) fallStart = py;
                else if (onGround)
                {
                    int damage = (int)Math.Floor(fallStart - py - 3);
                    fallStart = py;
                    Hurt(damage);
                }
                else if (py > fallStart) fallStart = py;

                if (py < -20) // упали за край мира
                {
                    if (gameMode == SURVIVAL) Hurt(MAX_HEALTH);
                    else Respawn();
                }
            }

            // Полёт: пробел - вверх, Shift - вниз, Ctrl - быстрее. Наблюдатель пролетает сквозь блоки.
            void FlyStep(double dt, double mx, double mz, double len)
            {
                double speed = keys.Contains(Keys.ControlKey) ? 22 : 10;
                double my = 0;
                if (keys.Contains(Keys.Space)) my += 1;
                if (keys.Contains(Keys.ShiftKey)) my -= 1;

                double sx = len > 0 ? mx / len * speed * dt : 0;
                double sz = len > 0 ? mz / len * speed * dt : 0;
                double sy = my * speed * 0.8 * dt;
                bool ghost = gameMode == SPECTATOR;

                if (ghost || !Collides(px + sx, py, pz)) px += sx;
                if (ghost || !Collides(px, py, pz + sz)) pz += sz;
                if (ghost || !Collides(px, py + sy, pz)) py += sy;
                else if (sy < 0) flying = false;          // опустились на землю - полёт выключается

                if (ghost && py < -10) py = -10;
                vy = 0;
                onGround = false;
                fallStart = py;
                airTimer = 0;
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

                if (screen != SCREEN_GAME) { RenderGL(); return; } // открыт список миров
                if (hurtFlash > 0) hurtFlash -= frame;

                autosaveTimer += frame;
                if (autosaveTimer > 60) { autosaveTimer = 0; SaveWorld(); }

                if (mouseCaptured)
                {
                    Point center = PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2));
                    int dx = Cursor.Position.X - center.X;
                    int dy = Cursor.Position.Y - center.Y;
                    yaw += dx * mouseSens;
                    pitch = Math.Max(-1.55, Math.Min(1.55, pitch - dy * 0.003));
                    Cursor.Position = center;
                }

                UpdateChunks(false);
                RemoveFarPigs();

                // Если меню НЕ открыто (!menuOpen), то обновляем физику игрока и свиней
                if (!menuOpen)
                {
                    UpdateMining(dt);
                    UpdateGenerators(dt);
                    // физика мелкими шагами, чтобы при низком FPS не проваливаться сквозь блоки
                    for (; dt > 0; dt -= 0.02)
                    {
                        double step = Math.Min(dt, 0.02);
                        Update(step);
                        foreach (Pig pig in pigs) UpdatePig(pig, step);
                    }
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
                if (screen != SCREEN_GAME)
                {
                    mouse = e.Location;
                    if (e.Button == MouseButtons.Left) ClickWorldScreen();
                    return;
                }
                if (menuOpen)
                {
                    mouse = e.Location;
                    ClickMenu(e.Button);
                    return;
                }
                if (inventoryOpen)
                {
                    mouse = e.Location;
                    ClickInventory(e.Button);
                    return;
                }
                if (!mouseCaptured) { CaptureMouse(true); return; }
                if (gameMode == SPECTATOR) return;        // наблюдатель ничего не трогает

                double cosP = Math.Cos(pitch);
                double dx = Math.Sin(yaw) * cosP, dy = Math.Sin(pitch), dz = Math.Cos(yaw) * cosP;
                Hit h;
                rayLiquids = e.Button == MouseButtons.Left && (ModifierKeys & Keys.Shift) != 0; // Shift + ЛКМ: убрать воду или лаву
                bool hitBlock = Raycast(px, py + 1.62, pz, dx, dy, dz, 6, out h);
                rayLiquids = false;

                double pigDist;
                int pigColor;
                Pig pig = RaycastPigs(px, py + 1.62, pz, dx, dy, dz, hitBlock ? h.Dist : 4, out pigDist, out pigColor);
                if (pig != null)
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        // свинья подпрыгивает и убегает от игрока
                        Slot weapon = inventory[hotbar];
                        pig.Health -= Damage(weapon.Count > 0 ? weapon.Block : AIR);
                        if (pig.Health <= 0) { pigs.Remove(pig); return; }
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
                    if (gameMode == CREATIVE) BreakBlock(h);
                    else { mining = true; mineProgress = 0; mineX = h.X; mineY = h.Y; mineZ = h.Z; }
                }
            else if (e.Button == MouseButtons.Right)
                {
                    // люк открывается и закрывается правой кнопкой, а с Shift рядом с ним ставится блок
                    if (h.Block == CHEST && (ModifierKeys & Keys.Shift) == 0) { OpenChest(h.X, h.Y, h.Z); return; } // ПКМ открывает сундук
                    if (IsTrapdoor(h.Block) && (ModifierKeys & Keys.Shift) == 0)
                    {
                        SetBlock(h.X, h.Y, h.Z, h.Block, (byte)(GetMeta(h.X, h.Y, h.Z) ^ 4));
                        return;
                    }

                    Slot slot = inventory[hotbar];
                    if (slot.Count == 0) return;

                    if (slot.Block == IRON_ITEM || slot.Block == GOLD_ITEM) return; // слитки не ставятся

                    if (IsTool(slot.Block))
                    {
                        // мотыга делает грядку, лопата - тропинку
                        if (GetBlock(h.X, h.Y + 1, h.Z) == AIR)
                        {
                            if (ToolType(slot.Block) == 4 && (h.Block == GRASS || h.Block == DIRT || h.Block == PATH)) SetBlock(h.X, h.Y, h.Z, FARMLAND);
                            else if (ToolType(slot.Block) == 3 && h.Block == GRASS) SetBlock(h.X, h.Y, h.Z, PATH);
                        }
                        return;
                    }

                    // на какой высоте клетки ткнули: выше середины - ступени и полублок встанут вверх ногами
                    double hitY = py + 1.62 + dy * h.Dist - h.Y;

                    // два полублока одного вида, положенные друг на друга, складываются в целый блок
                    if (IsSlab(slot.Block) && h.Block == slot.Block)
                    {
                        bool topHalf = (GetMeta(h.X, h.Y, h.Z) & 1) != 0;
                        if ((h.NY > 0 && !topHalf) || (h.NY < 0 && topHalf))
                        {
                            SetBlock(h.X, h.Y, h.Z, ShapedBase(slot.Block), 0);
                            Consume(slot);
                            return;
                        }
                    }

                int x = h.X + h.NX, y = h.Y + h.NY, z = h.Z + h.NZ;
                if (y < 0 || y >= WY || GetChunk(x, z) == null || !IsReplaceable(GetBlock(x, y, z))) return;

                if (IsBed(slot.Block))
                {
                    int f = FacingFromYaw();
                    int bdx, bdz;
                    BedStep(f, out bdx, out bdz);
                    int hx = x + bdx, hz = z + bdz;
                    if (GetChunk(hx, hz) == null || GetBlock(hx, y, hz) != AIR) return;
                    if (y == 0 || !IsFull(GetBlock(x, y - 1, z)) || !IsFull(GetBlock(hx, y - 1, hz))) return;

                    SetBlock(x, y, z, slot.Block, (byte)f);         // изножье
                    SetBlock(hx, y, hz, slot.Block, (byte)(f | 4)); // изголовье
                    if (Collides(px, py, pz) || pigs.Exists(q => PigCollides(q.X, q.Y, q.Z)))
                    {
                        SetBlock(x, y, z, AIR, 0);
                        SetBlock(hx, y, hz, AIR, 0);
                    }
                    else Consume(slot);
                    return;
                }

                if (IsPlant(slot.Block) || slot.Block == CACTUS)
                {
                    // растения нужна подходящая почва
                    ushort below = GetBlock(x, y - 1, z);
                    if (slot.Block == CACTUS) { if (below != SAND && below != CACTUS) return; }
                    else if (below != GRASS && below != DIRT) return;
                }

                byte meta = 0;

                if (IsShaped(slot.Block))
                {
                        int shape = ShapeOf(slot.Block);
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

                    // колонна и базальт ложатся по той стороне, на которую нажали
                    if (slot.Block == QUARTZ_PILLAR || slot.Block == BASALT) meta = (byte)(h.NX != 0 ? 1 : h.NZ != 0 ? 2 : 0);
                    if (slot.Block == CHEST) meta = (byte)((FacingFromYaw() + 2) % 4); // лицом к игроку
                    SetBlock(x, y, z, slot.Block, meta);
                    // не ставим блок в себя и в свинью
                    if (Collides(px, py, pz) || pigs.Exists(q => PigCollides(q.X, q.Y, q.Z))) SetBlock(x, y, z, AIR, 0);
                    else Consume(slot);
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                mouse = e.Location;
                if (menuOpen && draggingSlider != -1) UpdateSlider(mouse.X);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                draggingSlider = -1;
                if (e.Button == MouseButtons.Left) mining = false;
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (screen != SCREEN_GAME)
                {
                    if (screen == SCREEN_LIST)
                        listScroll = Math.Max(0, Math.Min(Math.Max(0, worlds.Count - ROWS), listScroll + (e.Delta > 0 ? -1 : 1)));
                    return;
                }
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
                if (screen != SCREEN_GAME) { WorldScreenKey(e); return; }
                bool firstPress = keys.Add(e.KeyCode);

                if (e.KeyCode == Keys.E && firstPress && !menuOpen && gameMode != SPECTATOR) ToggleInventory();
                else if (e.KeyCode == Keys.Escape)
                {
                    if (inventoryOpen) ToggleInventory();
                    else
                    {
                        menuOpen = !menuOpen;
                        draggingSlider = -1;
                        CaptureMouse(!menuOpen);
                        if (menuOpen) mouse = PointToClient(Cursor.Position);
                    }
                    return;
                }
                if (menuOpen) return;

                if (e.KeyCode == Keys.F4 && firstPress && !inventoryOpen) SetMode((gameMode + 1) % ModeNames.Length);
                if (e.KeyCode == Keys.Space && firstPress && gameMode == CREATIVE && !inventoryOpen)
                {
                    double now = clock.Elapsed.TotalSeconds;
                    if (now - lastSpace < 0.3)
                    {
                        flying = !flying;
                        vy = 0;
                        fallStart = py;
                        lastSpace = -10;
                    }
                    else lastSpace = now;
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
	