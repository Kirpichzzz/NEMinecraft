import javax.swing.*;
import java.awt.*;
import java.awt.event.*;
import java.awt.geom.Path2D;
import java.util.*;
import java.util.List;

// Свой интерфейс: всё, что можно нарисовать в 3D
interface Model {
    void addFaces(List<Face> out);
}

// Грань - плоский многоугольник, точки заданы как {x, y, z}; y - высота
class Face {
    final double[][] points;
    final Color color;
    double depth;

    Face(Color color, double[]... points) {
        this.color = color;
        this.points = points;
    }

    // Коробка из 5 граней (низ не виден), повёрнутая на угол angle
    static void box(List<Face> out, double x, double z, double y, double w, double h,
                    double len, double angle, Color color) {
        double[][] p = new double[8][];
        for (int i = 0; i < 8; i++) {
            double side = (i & 1) == 0 ? -w / 2 : w / 2;
            double front = (i & 2) == 0 ? -len / 2 : len / 2;
            p[i] = new double[]{
                x + side * Math.cos(angle) + front * Math.sin(angle),
                y + ((i & 4) == 0 ? 0 : h),
                z - side * Math.sin(angle) + front * Math.cos(angle)};
        }
        out.add(new Face(color, p[4], p[5], p[7], p[6]));
        out.add(new Face(color.darker(), p[0], p[1], p[5], p[4]));
        out.add(new Face(color.darker(), p[2], p[3], p[7], p[6]));
        out.add(new Face(color.darker().darker(), p[0], p[2], p[6], p[4]));
        out.add(new Face(color.darker().darker(), p[1], p[3], p[7], p[5]));
    }
}

class Tree implements Model {
    final double x, z;

    Tree(double x, double z) {
        this.x = x;
        this.z = z;
    }

    @Override
    public void addFaces(List<Face> out) {
        Face.box(out, x, z, 0, 0.8, 2, 0.8, 0, new Color(130, 85, 45));
        double[] top = {x, 8, z};
        double[][] b = {{x - 2.2, 2, z - 2.2}, {x + 2.2, 2, z - 2.2},
                        {x + 2.2, 2, z + 2.2}, {x - 2.2, 2, z + 2.2}};
        for (int i = 0; i < 4; i++) {
            out.add(new Face(new Color(20, 100 + i * 18, 45), b[i], b[(i + 1) % 4], top));
        }
    }
}

class Building implements Model {
    final double x, z, height;
    final Color color;

    Building(double x, double z, double height, Color color) {
        this.x = x;
        this.z = z;
        this.height = height;
        this.color = color;
    }

    @Override
    public void addFaces(List<Face> out) {
        Face.box(out, x, z, 0, 8, height, 8, 0, color);
    }
}

// Машина: состояние и внешний вид (и для игрока, и для ботов)
class RaceCar implements Model {
    double x, z, heading, moveAngle, speed;
    double topSpeed, grip;
    Color color = Color.RED;
    String name = "ТЫ";
    double progress;   // пройденный путь по кольцу в радианах
    double finishTime; // 0, пока не финишировал

    // Засчитывает продвижение, только если машина на трассе и не срезала
    boolean track() {
        double delta = Math.atan2(z, x) - progress;
        delta = Math.atan2(Math.sin(delta), Math.cos(delta));
        if (Math.abs(delta) > 0.35 || World.distanceToRoad(x, z) > 14) return false;
        progress += delta;
        return true;
    }

    @Override
    public void addFaces(List<Face> out) {
        double s = Math.sin(heading), c = Math.cos(heading);
        for (int side = -1; side <= 1; side += 2) {
            for (int end = -1; end <= 1; end += 2) { // четыре колеса
                Face.box(out, x + side * 1.05 * c + end * 1.3 * s,
                         z - side * 1.05 * s + end * 1.3 * c,
                         0, 0.45, 0.8, 0.9, heading, new Color(45, 45, 45));
            }
        }
        Face.box(out, x, z, 0.4, 2, 0.7, 4, heading, color);                  // кузов
        Face.box(out, x - 0.4 * s, z - 0.4 * c, 1.1, 1.7, 0.6, 1.8, heading,
                 new Color(150, 210, 255));                                   // кабина
    }
}

// Свой интерфейс: тот, кто сам управляет своей машиной
interface Driver {
    void drive(double dt, double playerProgress);
}

// Соперник, едущий по трассе
class Bot extends RaceCar implements Driver {
    private final double cruise;
    private final Random random;
    private double lane, targetLane, boostTime;

    Bot(String name, Color color, double cruise, double lane, long seed) {
        this.name = name;
        this.color = color;
        this.cruise = cruise;
        this.lane = targetLane = lane;
        this.random = new Random(seed);
    }

    // Ставит бота на стартовую решётку
    void place(double t) {
        double[] p = World.road(t), n = World.side(t), q = World.road(t + 0.01);
        x = p[0] + n[0] * lane;
        z = p[1] + n[1] * lane;
        heading = moveAngle = Math.atan2(q[0] - p[0], q[1] - p[1]);
        progress = t;
    }

    void boost() {
        boostTime = 1.5;
    }

    @Override
    public void drive(double dt, double playerProgress) {
        if (random.nextInt(150) == 0) targetLane = random.nextDouble() * 10 - 5;
        if (random.nextInt(600) == 0) boost();

        // "Резинка": отставшие боты чуть ускоряются, лидеры чуть сбавляют
        double gap = playerProgress - progress;
        double target = cruise * (1 + Math.max(-0.08, Math.min(0.08, gap * 0.15)));
        if (boostTime > 0) {
            boostTime -= dt;
            target *= 1.3;
        }
        speed += Math.max(-25 * dt, Math.min(16 * dt, target - speed));
        lane += Math.max(-4 * dt, Math.min(4 * dt, targetLane - lane));

        // Едем к точке немного впереди на своей полосе
        double t = Math.atan2(z, x) + 0.07;
        double[] p = World.road(t), n = World.side(t);
        heading = Math.atan2(p[0] + n[0] * lane - x, p[1] + n[1] * lane - z);
        moveAngle = heading;
        x += Math.sin(heading) * speed * dt;
        z += Math.cos(heading) * speed * dt;
        track();
    }
}

// Игровой мир: управление, правила и 3D-графика
class World extends JPanel {
    static final int LAPS = 2;
    static final double[] PADS = {0.7, 1.9, 3.2, 4.4, 5.5}; // ускорители на трассе
    final RaceCar car = new RaceCar();
    final List<Bot> bots = new ArrayList<>();
    private final List<Model> scenery = new ArrayList<>();

    boolean up, down, left, right, brake, boost;
    double nitro, raceTime, countdown;
    int points;
    private int drift;
    private double camAngle, padTime;
    private String message = "";
    private int messageTime;

    World() {
        setPreferredSize(new Dimension(900, 540));
        Random r = new Random(7); // одинаковый мир при каждом запуске
        while (scenery.size() < 220) {
            double x = r.nextDouble() * 420 - 210, z = r.nextDouble() * 420 - 210;
            if (distanceToRoad(x, z) < 14) continue;
            if (r.nextInt(8) == 0) {
                Color c = new Color(120 + r.nextInt(130), 110 + r.nextInt(100), 120 + r.nextInt(130));
                scenery.add(new Building(x, z, 8 + r.nextInt(18), c));
            } else {
                scenery.add(new Tree(x, z));
            }
        }
        reset(45, 0.12, Color.RED, 0.93);
    }

    // Точка на кольцевой дороге, t от 0 до 2π
    static double[] road(double t) {
        double radius = 130 + 30 * Math.sin(3 * t);
        return new double[]{radius * Math.cos(t), radius * Math.sin(t)};
    }

    static double distanceToRoad(double x, double z) {
        double best = 1e9;
        for (int i = 0; i < 360; i++) {
            double[] p = road(Math.toRadians(i));
            best = Math.min(best, Math.hypot(x - p[0], z - p[1]));
        }
        return best;
    }

    void reset(double topSpeed, double grip, Color color, double level) {
        double[] a = road(0), b = road(0.02);
        car.x = a[0];
        car.z = a[1];
        car.heading = car.moveAngle = camAngle = Math.atan2(b[0] - a[0], b[1] - a[1]);
        car.speed = car.progress = car.finishTime = 0;
        car.topSpeed = topSpeed;
        car.grip = grip;
        car.color = color;
        up = down = left = right = brake = boost = false;
        raceTime = nitro = padTime = 0;
        points = drift = messageTime = 0;
        countdown = 3;

        String[] names = {"Макс", "Лиса", "Гром", "Ника", "Турбо"};
        Color[] colors = {Color.BLUE, Color.CYAN, Color.PINK, Color.WHITE, Color.BLACK};
        bots.clear();
        for (int i = 0; i < names.length; i++) {
            Bot bot = new Bot(names[i], colors[i], (45 + i * 2.2) * level, i % 2 == 0 ? -4 : 4, i + 1);
            bot.place(0.03 + i * 0.025);
            bots.add(bot);
        }
    }

    boolean isOver() {
        return car.finishTime > 0;
    }

    // Все участники, отсортированные по местам
    List<RaceCar> standings() {
        List<RaceCar> all = new ArrayList<>(bots);
        all.add(car);
        all.sort((a, b) -> {
            if (a.finishTime > 0 && b.finishTime > 0) return Double.compare(a.finishTime, b.finishTime);
            if (a.finishTime > 0) return -1;
            if (b.finishTime > 0) return 1;
            return Double.compare(b.progress, a.progress);
        });
        return all;
    }

    int place() {
        return standings().indexOf(car) + 1;
    }

    // Один шаг игры, dt - время в секундах
    void update(double dt) {
        if (messageTime > 0) messageTime--;
        if (countdown > 0) { // ждём старта
            countdown -= dt;
            if (countdown <= 0) show("СТАРТ!");
            return;
        }
        raceTime += dt;
        drivePlayer(dt);
        for (Bot bot : bots) bot.drive(dt, car.progress);

        double goal = LAPS * 2 * Math.PI;
        for (RaceCar r : standings()) {
            if (r.finishTime == 0 && r.progress >= goal) r.finishTime = raceTime;
        }
        checkPads();
        collideCars();

        double diff = Math.atan2(Math.sin(car.heading - camAngle), Math.cos(car.heading - camAngle));
        camAngle += diff * 0.1;
    }

    private void drivePlayer(double dt) {
        boolean offRoad = distanceToRoad(car.x, car.z) > 8;
        double max = car.topSpeed * (offRoad ? 0.5 : 1);

        // Воздушный мешок: едешь сразу за соперником - разгоняешься
        boolean slipstream = false;
        for (Bot b : bots) {
            double dx = b.x - car.x, dz = b.z - car.z;
            double ahead = dx * Math.sin(car.heading) + dz * Math.cos(car.heading);
            double aside = dx * Math.cos(car.heading) - dz * Math.sin(car.heading);
            if (ahead > 4 && ahead < 18 && Math.abs(aside) < 2.5) slipstream = true;
        }
        if (slipstream && car.speed > 20) {
            max *= 1.15;
            car.speed += 8 * dt;
            nitro = Math.min(100, nitro + 15 * dt);
            show("ВОЗДУШНЫЙ МЕШОК");
        }
        if (padTime > 0) {
            padTime -= dt;
            max *= 1.35;
            car.speed += 35 * dt;
        }
        if (boost && nitro > 0) {
            max *= 1.4;
            car.speed += 40 * dt;
            nitro = Math.max(0, nitro - 35 * dt);
        }
        if (up) car.speed += 18 * dt;
        if (down) car.speed -= 30 * dt;
        if (!up && !down) car.speed *= 0.99;
        if (brake) car.speed *= 0.992;
        if (car.speed > max) car.speed -= (car.speed - max) * 0.08;
        car.speed = Math.max(-12, car.speed);

        // Поворот: чем медленнее машина, тем слабее руль
        int turn = (right ? 1 : 0) - (left ? 1 : 0);
        double power = Math.max(-1, Math.min(1, car.speed / 12));
        car.heading += turn * (brake ? 2.4 : 1.6) * power * dt;

        // Занос: направление движения "догоняет" направление носа
        double slip = Math.atan2(Math.sin(car.heading - car.moveAngle),
                                 Math.cos(car.heading - car.moveAngle));
        car.moveAngle += slip * (brake ? 0.03 : car.grip);

        if (Math.abs(slip) > 0.2 && car.speed > 15) {
            drift += (int) (Math.abs(slip) * car.speed / 4);
            nitro = Math.min(100, nitro + 30 * dt);
        } else if (drift > 0) {
            points += drift;
            show("ДРИФТ +" + drift);
            drift = 0;
        }

        double oldX = car.x, oldZ = car.z;
        car.x += Math.sin(car.moveAngle) * car.speed * dt;
        car.z += Math.cos(car.moveAngle) * car.speed * dt;

        for (Model m : scenery) { // столкновения с деревьями и домами
            boolean hit = false;
            if (m instanceof Tree) {
                Tree t = (Tree) m;
                hit = Math.hypot(car.x - t.x, car.z - t.z) < 1.8;
            } else if (m instanceof Building) {
                Building b = (Building) m;
                hit = Math.abs(car.x - b.x) < 5 && Math.abs(car.z - b.z) < 5;
            }
            if (hit) {
                car.x = oldX;
                car.z = oldZ;
                car.speed *= -0.3;
                drift = 0;
                break;
            }
        }
        if (!car.track() && car.speed > 5) show("ВЕРНИСЬ НА ТРАССУ!");
    }

    // Синие полосы ускоряют всех, кто по ним проехал
    private void checkPads() {
        for (double t : PADS) {
            double[] p = road(t);
            if (Math.hypot(car.x - p[0], car.z - p[1]) < 6) {
                padTime = 1;
                nitro = Math.min(100, nitro + 1);
                show("УСКОРИТЕЛЬ!");
            }
            for (Bot b : bots) {
                if (Math.hypot(b.x - p[0], b.z - p[1]) < 4) b.boost();
            }
        }
    }

    // Машины расталкивают друг друга
    private void collideCars() {
        for (Bot b : bots) {
            double dx = car.x - b.x, dz = car.z - b.z;
            double d = Math.hypot(dx, dz);
            if (d < 2.8 && d > 0.01) {
                double push = (2.8 - d) / 2;
                car.x += dx / d * push;
                car.z += dz / d * push;
                b.x -= dx / d * push;
                b.z -= dz / d * push;
                car.speed *= 0.985;
                b.speed *= 0.985;
            }
        }
    }

    private void show(String text) {
        message = text;
        messageTime = 50;
    }

    // ---------- Графика ----------

    // Переводит грань в координаты камеры и рисует на экране
    private void drawFace(Graphics2D g, Face face) {
        double camX = car.x - Math.sin(camAngle) * 11, camZ = car.z - Math.cos(camAngle) * 11;
        double s = Math.sin(camAngle), c = Math.cos(camAngle);
        List<double[]> view = new ArrayList<>();
        for (double[] p : face.points) {
            double dx = p[0] - camX, dz = p[2] - camZ;
            view.add(new double[]{dx * c - dz * s, p[1] - 4.5, dx * s + dz * c});
        }

        // Отсекаем то, что оказалось за камерой
        double near = 1;
        List<double[]> clipped = new ArrayList<>();
        for (int i = 0; i < view.size(); i++) {
            double[] a = view.get(i), b = view.get((i + 1) % view.size());
            if (a[2] >= near) clipped.add(a);
            if ((a[2] >= near) != (b[2] >= near)) {
                double k = (near - a[2]) / (b[2] - a[2]);
                clipped.add(new double[]{a[0] + (b[0] - a[0]) * k, a[1] + (b[1] - a[1]) * k, near});
            }
        }
        if (clipped.size() < 3) return;

        double focus = getWidth() * 0.7, horizon = getHeight() * 0.4;
        Path2D.Double path = new Path2D.Double();
        for (int i = 0; i < clipped.size(); i++) { // перспектива: дальше = меньше
            double[] p = clipped.get(i);
            double sx = getWidth() / 2.0 + p[0] * focus / p[2];
            double sy = horizon - p[1] * focus / p[2];
            if (i == 0) path.moveTo(sx, sy);
            else path.lineTo(sx, sy);
        }
        path.closePath();
        g.setColor(face.color);
        g.fill(path);
    }

    private double distanceToCamera(Face f) {
        double camX = car.x - Math.sin(camAngle) * 11, camZ = car.z - Math.cos(camAngle) * 11;
        double x = 0, y = 0, z = 0;
        for (double[] p : f.points) {
            x += p[0];
            y += p[1];
            z += p[2];
        }
        int n = f.points.length;
        x = x / n - camX;
        y = y / n - 4.5;
        z = z / n - camZ;
        return x * x + y * y + z * z;
    }

    @Override
    protected void paintComponent(Graphics graphics) {
        super.paintComponent(graphics);
        Graphics2D g = (Graphics2D) graphics;
        g.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON);
        int w = getWidth(), h = getHeight(), horizon = (int) (h * 0.4);

        g.setPaint(new GradientPaint(0, 0, new Color(60, 40, 130), 0, horizon, new Color(255, 160, 110)));
        g.fillRect(0, 0, w, horizon);
        g.setColor(new Color(75, 150, 70));
        g.fillRect(0, horizon, w, h - horizon);

        // Сначала дорога: она всегда лежит под объектами
        int parts = 160;
        for (int i = 0; i < parts; i++) {
            double t1 = i * 2 * Math.PI / parts, t2 = (i + 1) * 2 * Math.PI / parts;
            drawFace(g, roadPiece(t1, t2, -8, 8, new Color(70, 70, 78)));
            if (i % 2 == 0) drawFace(g, roadPiece(t1, t2, -0.25, 0.25, Color.WHITE));
        }

        for (double t : PADS) { // ускорители
            drawFace(g, roadPiece(t - 0.02, t + 0.02, -5, 5, new Color(0, 190, 255)));
        }

        List<Face> faces = new ArrayList<>();
        for (Model m : scenery) m.addFaces(faces);
        car.addFaces(faces);
        for (Bot b : bots) b.addFaces(faces);
        addFinish(faces);

        for (Face f : faces) f.depth = distanceToCamera(f);
        faces.removeIf(f -> f.depth > 180 * 180);
        faces.sort((a, b) -> Double.compare(b.depth, a.depth)); // дальние рисуем первыми
        for (Face f : faces) drawFace(g, f);

        drawHud(g);
    }

    private Face roadPiece(double t1, double t2, double from, double to, Color color) {
        double[] a = road(t1), b = road(t2);
        double[] n = side(t1), m = side(t2); // у соседних кусков общий край - нет щелей
        return new Face(color,
                new double[]{a[0] + n[0] * from, 0, a[1] + n[1] * from},
                new double[]{a[0] + n[0] * to, 0, a[1] + n[1] * to},
                new double[]{b[0] + m[0] * to, 0, b[1] + m[1] * to},
                new double[]{b[0] + m[0] * from, 0, b[1] + m[1] * from});
    }

    // Единичный вектор поперёк дороги в точке t
    static double[] side(double t) {
        double[] p = road(t - 0.001), q = road(t + 0.001);
        double len = Math.hypot(q[0] - p[0], q[1] - p[1]);
        return new double[]{(q[1] - p[1]) / len, -(q[0] - p[0]) / len};
    }

    // Финишная арка на старте
    private void addFinish(List<Face> faces) {
        double[] a = road(0), b = road(0.01);
        double angle = Math.atan2(b[0] - a[0], b[1] - a[1]);
        for (int side = -1; side <= 1; side += 2) {
            Face.box(faces, a[0] + side * 9 * Math.cos(angle), a[1] - side * 9 * Math.sin(angle),
                     0, 1, 7, 1, angle, Color.YELLOW);
        }
        Face.box(faces, a[0], a[1], 7, 19, 1.2, 0.6, angle, Color.YELLOW);
    }

    private void drawHud(Graphics2D g) {
        g.setColor(Color.WHITE);
        g.setFont(new Font("SansSerif", Font.BOLD, 34));
        g.drawString((int) Math.abs(car.speed * 5) + " км/ч", 20, getHeight() - 20);

        // Таблица мест
        g.setFont(new Font("SansSerif", Font.BOLD, 18));
        List<RaceCar> order = standings();
        for (int i = 0; i < order.size(); i++) {
            g.setColor(order.get(i) == car ? Color.YELLOW : Color.WHITE);
            g.drawString((i + 1) + ". " + order.get(i).name, 20, 30 + i * 22);
        }

        // Мини-карта: дорога и все участники
        int cx = getWidth() - 90, cy = 90;
        g.setColor(Color.WHITE);
        for (int i = 0; i < 120; i++) {
            double[] p = road(i * 2 * Math.PI / 120);
            g.fillRect(cx + (int) (p[0] * 0.45), cy - (int) (p[1] * 0.45), 3, 3);
        }
        for (Bot b : bots) {
            g.setColor(b.color);
            g.fillOval(cx + (int) (b.x * 0.45) - 4, cy - (int) (b.z * 0.45) - 4, 9, 9);
        }
        g.setColor(Color.RED);
        g.fillOval(cx + (int) (car.x * 0.45) - 5, cy - (int) (car.z * 0.45) - 5, 11, 11);

        g.setColor(Color.YELLOW);
        g.setFont(new Font("SansSerif", Font.BOLD, countdown > 0 ? 90 : 28));
        String text = countdown > 0 ? String.valueOf((int) Math.ceil(countdown))
                : drift > 0 ? "ДРИФТ " + drift : messageTime > 0 ? message : "";
        g.drawString(text, (getWidth() - g.getFontMetrics().stringWidth(text)) / 2, 130);
    }
}

// Главное окно
public class Festival3D extends JFrame implements ActionListener {
    private final CardLayout cards = new CardLayout();
    private final JPanel root = new JPanel(cards);
    private final World world = new World();
    private final javax.swing.Timer timer = new javax.swing.Timer(16, this);

    private final JRadioButton sport = new JRadioButton("Спорткар: быстрый", true);
    private final JRadioButton drifter = new JRadioButton("Дрифт-кар: скользит");
    private final JRadioButton jeep = new JRadioButton("Джип: цепкий, но медленный");
    private final JRadioButton easy = new JRadioButton("Легко");
    private final JRadioButton normal = new JRadioButton("Нормально", true);
    private final JRadioButton hard = new JRadioButton("Сложно");
    private final JButton startButton = new JButton("На старт!");
    private final JButton menuButton = new JButton("В меню");
    private final JLabel info = new JLabel();
    private final JLabel resultLabel = new JLabel("", SwingConstants.CENTER);
    private final JProgressBar nitroBar = new JProgressBar(0, 100);

    public Festival3D() {
        super("Фестиваль скорости 3D");
        setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE);
        root.add(createMenu(), "menu");
        root.add(createGameScreen(), "game");
        root.add(createResult(), "result");
        add(root);
        startButton.addActionListener(this);
        menuButton.addActionListener(this);

        bindKey(KeyEvent.VK_UP, v -> world.up = v);
        bindKey(KeyEvent.VK_DOWN, v -> world.down = v);
        bindKey(KeyEvent.VK_LEFT, v -> world.left = v);
        bindKey(KeyEvent.VK_RIGHT, v -> world.right = v);
        bindKey(KeyEvent.VK_SPACE, v -> world.brake = v);
        bindKey(KeyEvent.VK_N, v -> world.boost = v);

        pack();
        setLocationRelativeTo(null);
    }

    // Функциональный интерфейс: получает true (нажали) или false (отпустили)
    interface KeyState {
        void set(boolean pressed);
    }

    private void bindKey(int code, KeyState state) {
        for (boolean pressed : new boolean[]{true, false}) {
            String name = code + ":" + pressed;
            root.getInputMap(JComponent.WHEN_IN_FOCUSED_WINDOW)
                    .put(KeyStroke.getKeyStroke(code, 0, !pressed), name);
            root.getActionMap().put(name, new AbstractAction() {
                @Override
                public void actionPerformed(ActionEvent e) {
                    state.set(pressed);
                }
            });
        }
    }

    private JPanel createMenu() {
        JPanel panel = new JPanel(new GridLayout(7, 1));
        panel.setBorder(BorderFactory.createEmptyBorder(60, 250, 60, 250));
        panel.add(new JLabel("<html><h1>Фестиваль скорости</h1></html>", SwingConstants.CENTER));
        panel.add(new JLabel("<html>Стрелки: газ и руль. Пробел: ручник. N: нитро.<br>"
                + "Обгони 5 соперников за 2 круга! Лови синие ускорители.</html>"));
        ButtonGroup group = new ButtonGroup();
        for (JRadioButton b : new JRadioButton[]{sport, drifter, jeep}) {
            group.add(b);
            panel.add(b);
        }
        JPanel levels = new JPanel();
        ButtonGroup levelGroup = new ButtonGroup();
        for (JRadioButton b : new JRadioButton[]{easy, normal, hard}) {
            levelGroup.add(b);
            levels.add(b);
        }
        panel.add(levels);
        panel.add(startButton);
        return panel;
    }

    private JPanel createGameScreen() {
        JPanel panel = new JPanel(new BorderLayout());
        JPanel top = new JPanel(new GridLayout(1, 2));
        nitroBar.setStringPainted(true);
        nitroBar.setString("Нитро (N)");
        top.add(info);
        top.add(nitroBar);
        panel.add(top, BorderLayout.NORTH);
        panel.add(world, BorderLayout.CENTER);
        return panel;
    }

    private JPanel createResult() {
        JPanel panel = new JPanel(new BorderLayout());
        panel.add(resultLabel, BorderLayout.CENTER);
        panel.add(menuButton, BorderLayout.SOUTH);
        return panel;
    }

    @Override
    public void actionPerformed(ActionEvent e) {
        if (e.getSource() == startButton) {
            double level = easy.isSelected() ? 0.85 : normal.isSelected() ? 0.93 : 1.02;
            if (sport.isSelected()) world.reset(48, 0.12, Color.RED, level);
            else if (drifter.isSelected()) world.reset(47, 0.07, new Color(160, 60, 220), level);
            else world.reset(46, 0.25, new Color(240, 130, 20), level);
            updateInfo();
            cards.show(root, "game");
            timer.start();
        } else if (e.getSource() == menuButton) {
            cards.show(root, "menu");
        } else if (e.getSource() == timer) {
            world.update(0.016);
            updateInfo();
            world.repaint();
            if (world.isOver()) finish();
        }
    }

    private void updateInfo() {
        int lap = (int) (Math.max(0, world.car.progress) / (2 * Math.PI));
        info.setText(String.format("  Место: %d/6   Круг: %d/%d   Время: %.1f   Очки: %d",
                world.place(), Math.min(lap + 1, World.LAPS), World.LAPS,
                world.raceTime, world.points));
        nitroBar.setValue((int) world.nitro);
    }

    private void finish() {
        timer.stop();
        int place = world.place();
        StringBuilder text = new StringBuilder("<html><div style='text-align:center'><h1>");
        text.append(place == 1 ? "ПОБЕДА!" : "Финиш: " + place + " место").append("</h1>");
        int i = 1;
        for (RaceCar r : world.standings()) {
            String time = r.finishTime > 0 ? String.format("%.1f сек", r.finishTime) : "ещё едет";
            text.append("<h3>").append(i++).append(". ").append(r.name)
                    .append(" - ").append(time).append("</h3>");
        }
        text.append("Очки за дрифт: ").append(world.points).append("</div></html>");
        resultLabel.setText(text.toString());
        cards.show(root, "result");
    }

    public static void main(String[] args) {
        SwingUtilities.invokeLater(() -> new Festival3D().setVisible(true));
    }
}
