using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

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
        const int WX = 64, WY = 32, WZ = 64;

        // Разрешение рендера, меняется клавишами F1-F4
        int RW, RH;
        double fps;

        // Типы блоков
        const byte AIR = 0, GRASS = 1, DIRT = 2, BEDROCK = 3;

        readonly byte[,,] world = new byte[WX, WY, WZ];
        readonly int[][] textures = new int[5][]; // 1 трава верх, 2 земля, 3 бедрок, 4 трава бок

        Bitmap screen;
        int[] pixels;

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
        readonly Bitmap[][] icons = new Bitmap[4][]; // грани значков: верх, лево, право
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
            SetResolution(320, 180);
            ClientSize = new Size(960, 540);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            KeyPreview = true;

            GenerateTextures();
            LoadTexture(1, "grass_block_top.png", true);
            LoadTexture(2, "dirt.png", false);
            LoadTexture(3, "bedrock.png", false);
            LoadTexture(4, "grass_block_side.png", false);
            GenerateWorld();
            Respawn();
            InitInventory();
            SpawnPigs();

            timer.Interval = 15;
            timer.Tick += GameTick;
            timer.Start();
        }

        void SetResolution(int width, int height)
        {
            RW = width;
            RH = height;
            if (screen != null) screen.Dispose();
            screen = new Bitmap(RW, RH, PixelFormat.Format32bppRgb);
            pixels = new int[RW * RH];
        }

        // ---------- Мир ----------

        void GenerateWorld()
        {
            for (int x = 0; x < WX; x++)
                for (int z = 0; z < WZ; z++)
                {
                    world[x, 0, z] = BEDROCK;
                    world[x, 1, z] = DIRT;
                    world[x, 2, z] = DIRT;
                    world[x, 3, z] = DIRT;
                    world[x, 4, z] = GRASS;
                }
        }

        void GenerateTextures()
        {
            var rnd = new Random(7);
            // Палитры: несколько оттенков дают "крупнопиксельный" вид
            int[] greens = { Rgb(72, 112, 48), Rgb(84, 130, 54), Rgb(96, 146, 62), Rgb(110, 160, 70) };
            int[] browns = { Rgb(92, 62, 42), Rgb(116, 80, 52), Rgb(138, 96, 62), Rgb(166, 120, 80) };
            int[] grays = { Rgb(40, 40, 42), Rgb(68, 68, 70), Rgb(98, 98, 100), Rgb(136, 136, 138) };

            for (int t = 1; t <= 4; t++) textures[t] = new int[16 * 16];

            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    int i = y * 16 + x;
                    textures[1][i] = greens[rnd.Next(4)];
                    textures[2][i] = rnd.Next(20) == 0 ? Rgb(132, 128, 122) : browns[rnd.Next(4)]; // камешки
                    textures[3][i] = grays[rnd.Next(4)];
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

        bool Inside(int x, int y, int z)
        {
            return x >= 0 && x < WX && y >= 0 && y < WY && z >= 0 && z < WZ;
        }

        byte GetBlock(int x, int y, int z)
        {
            return Inside(x, y, z) ? world[x, y, z] : AIR;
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
                var pig = new Pig { X = WX / 2 + 0.5 + (i - 1) * 3, Y = 5, Z = WZ / 2 + 5.5, Yaw = Math.PI };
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

                if (pig.OnGround && !HasGround(aheadX, pig.Y, aheadZ))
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

            if (pig.Y < -20) { pig.X = WX / 2 + 0.5; pig.Y = WY - 2; pig.Z = WZ / 2 + 0.5; }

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

        // ---------- Рендер ----------

        void Render()
        {
            double sinY = Math.Sin(yaw), cosY = Math.Cos(yaw);
            double sinP = Math.Sin(pitch), cosP = Math.Cos(pitch);

            double fx = sinY * cosP, fy = sinP, fz = cosY * cosP;
            double rx = cosY, rz = -sinY;
            double ux = -sinY * sinP, uy = cosP, uz = -cosY * sinP;

            double fov = Math.Tan(75 * Math.PI / 360);
            double aspect = (double)RW / RH;
            double ex = px, ey = py + 1.62, ez = pz;

            // Блок, на который смотрим (для подсветки)
            Hit target;
            bool hasTarget = Raycast(ex, ey, ez, fx, fy, fz, 6, out target);
            double aimDist;
            int aimColor;
            if (RaycastPigs(ex, ey, ez, fx, fy, fz, hasTarget ? target.Dist : 6, out aimDist, out aimColor) != null)
                hasTarget = false; // прицел на свинье - блок за ней не подсвечиваем

            Parallel.For(0, RH, j =>
            {
                double v = (1 - 2 * (j + 0.5) / RH) * fov;
                for (int i = 0; i < RW; i++)
                {
                    double u = (2 * (i + 0.5) / RW - 1) * fov * aspect;

                    double dx = fx + rx * u + ux * v;
                    double dy = fy + uy * v;
                    double dz = fz + rz * u + uz * v;
                    double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    dx /= len; dy /= len; dz /= len;

                    int sky = Rgb((int)(160 - 70 * Math.Max(0, dy)),
                                  (int)(205 - 50 * Math.Max(0, dy)), 255);

                    Hit h;
                    bool hitBlock = Raycast(ex, ey, ez, dx, dy, dz, 60, out h);

                    double pigDist;
                    int pigColor;
                    if (RaycastPigs(ex, ey, ez, dx, dy, dz, hitBlock ? h.Dist : 60, out pigDist, out pigColor) != null)
                    {
                        pixels[j * RW + i] = pigColor;
                        continue;
                    }

                    if (!hitBlock)
                    {
                        pixels[j * RW + i] = sky;
                        continue;
                    }

                    // Координаты точки на грани
                    double hx = ex + dx * h.Dist;
                    double hy = ey + dy * h.Dist;
                    double hz = ez + dz * h.Dist;

                    double tu, tv, light;
                    int tex = h.Block;

                    if (h.NY != 0)
                    {
                        tu = hx; tv = hz;
                        light = h.NY > 0 ? 1.0 : 0.5;
                        if (h.Block == GRASS && h.NY < 0) tex = DIRT;
                    }
                    else
                    {
                        tu = h.NX != 0 ? hz : hx;
                        tv = -hy;
                        light = h.NX != 0 ? 0.75 : 0.62;
                        if (h.Block == GRASS) tex = 4;
                    }

                    int a = (int)((tu - Math.Floor(tu)) * 16) & 15;
                    int b = (int)((tv - Math.Floor(tv)) * 16) & 15;
                    int c = textures[tex][b * 16 + a];

                    if (hasTarget && h.X == target.X && h.Y == target.Y && h.Z == target.Z)
                    {
                        light *= (a == 0 || a == 15 || b == 0 || b == 15) ? 0.25 : 1.2;
                    }

                    // Туман вдали
                    double fog = Math.Max(0, Math.Min(1, (h.Dist - 35) / 25));
                    int r = (int)(((c >> 16) & 255) * light * (1 - fog) + ((sky >> 16) & 255) * fog);
                    int g = (int)(((c >> 8) & 255) * light * (1 - fog) + ((sky >> 8) & 255) * fog);
                    int bl = (int)((c & 255) * light * (1 - fog) + (sky & 255) * fog);

                    pixels[j * RW + i] = Rgb(r, g, bl);
                }
            });

            BitmapData data = screen.LockBits(new Rectangle(0, 0, RW, RH),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            screen.UnlockBits(data);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(screen, ClientRectangle);

            if (!inventoryOpen)
            {
                // Прицел
                int cx = ClientSize.Width / 2, cy = ClientSize.Height / 2;
                g.DrawLine(Pens.White, cx - 10, cy, cx + 10, cy);
                g.DrawLine(Pens.White, cx, cy - 10, cx, cy + 10);
            }

            DrawInventory(g);

            string help = mouseCaptured
                ? "WASD - ходить, Пробел - прыжок, Shift - бег, ЛКМ - сломать, ПКМ - поставить\n" +
                  "1-9 или колесо - выбор, E - инвентарь, R - в начало, F11 - весь экран, Esc - отпустить мышь\n" +
                  "F1-F4 - качество, сейчас " + RW + "x" + RH + ", FPS: " + (int)fps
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

            for (byte block = GRASS; block <= BEDROCK; block++)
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
            px = WX / 2 + 0.5;
            pz = WZ / 2 + 0.5;
            py = 5;
            vy = 0;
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
            double now = clock.Elapsed.TotalSeconds;
            double frame = now - lastTime;
            double dt = Math.Min(frame, 0.2);
            lastTime = now;
            if (frame > 0) fps = fps * 0.9 + 0.1 / frame; // сглаженный счётчик кадров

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

            // физика мелкими шагами, чтобы при низком FPS не проваливаться сквозь блоки
            for (; dt > 0; dt -= 0.02)
            {
                double step = Math.Min(dt, 0.02);
                Update(step);
                foreach (Pig pig in pigs) UpdatePig(pig, step);
            }
            Render();
            Invalidate();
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
                if (h.Block != BEDROCK && AddItem(h.Block, 1) == 0) world[h.X, h.Y, h.Z] = AIR;
            }
            else if (e.Button == MouseButtons.Right)
            {
                int x = h.X + h.NX, y = h.Y + h.NY, z = h.Z + h.NZ;
                Slot slot = inventory[hotbar];
                if (slot.Count > 0 && Inside(x, y, z) && world[x, y, z] == AIR)
                {
                    world[x, y, z] = slot.Block;
                    // не ставим блок в себя и в свинью
                    if (Collides(px, py, pz) || pigs.Exists(q => PigCollides(q.X, q.Y, q.Z))) world[x, y, z] = AIR;
                    else slot.Count--;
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
            if (e.KeyCode == Keys.F1) SetResolution(320, 180);
            if (e.KeyCode == Keys.F2) SetResolution(640, 360);
            if (e.KeyCode == Keys.F3) SetResolution(1280, 720);
            if (e.KeyCode == Keys.F4) SetResolution(1920, 1080);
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
