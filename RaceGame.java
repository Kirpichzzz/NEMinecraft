import javax.swing.*;
import java.awt.*;
import java.awt.event.*;
import java.util.ArrayList;
import java.util.Random;

// Свой интерфейс: всё, что едет по дороге
interface RoadObject {
    void move(int speed);
    void draw(Graphics g);
    Rectangle getBounds();
}

// Машина (и игрока, и соперника)
class Car implements RoadObject {
    int x, y, lane;
    final Color color;

    Car(int lane, int y, Color color) {
        this.lane = lane;
        this.x = GamePanel.laneX(lane);
        this.y = y;
        this.color = color;
    }

    @Override
    public void move(int speed) {
        y += speed;
    }

    @Override
    public void draw(Graphics g) {
        g.setColor(Color.BLACK); // колёса
        g.fillRect(x - 5, y + 8, 8, 18);
        g.fillRect(x + 47, y + 8, 8, 18);
        g.fillRect(x - 5, y + 54, 8, 18);
        g.fillRect(x + 47, y + 54, 8, 18);
        g.setColor(color); // кузов
        g.fillRoundRect(x, y, 50, 80, 18, 18);
        g.setColor(new Color(180, 220, 255)); // стёкла
        g.fillRect(x + 8, y + 18, 34, 14);
        g.fillRect(x + 10, y + 56, 30, 10);
    }

    @Override
    public Rectangle getBounds() {
        return new Rectangle(x, y, 50, 80);
    }
}

// Канистра с топливом
class Fuel implements RoadObject {
    final int x;
    int y;

    Fuel(int lane, int y) {
        this.x = GamePanel.laneX(lane) + 10;
        this.y = y;
    }

    @Override
    public void move(int speed) {
        y += speed;
    }

    @Override
    public void draw(Graphics g) {
        g.setColor(new Color(40, 200, 80));
        g.fillRoundRect(x, y, 30, 40, 8, 8);
        g.setColor(Color.WHITE);
        g.setFont(new Font("SansSerif", Font.BOLD, 20));
        g.drawString("F", x + 9, y + 28);
    }

    @Override
    public Rectangle getBounds() {
        return new Rectangle(x, y, 30, 40);
    }
}

// Игровое поле: рисование и правила
class GamePanel extends JPanel {
    static final int WIDTH = 400, HEIGHT = 560, LANES = 4;

    private final ArrayList<RoadObject> objects = new ArrayList<>();
    private final Random random = new Random();
    private Car player;

    double fuel;
    int nitro, score, combo, lives;
    private int nitroTime, safeTime, sinceSpawn, lineOffset, baseSpeed;
    private String message = "";
    private int messageTime;

    GamePanel() {
        setPreferredSize(new Dimension(WIDTH, HEIGHT));
        setBackground(new Color(60, 60, 65));
        reset(5);
    }

    static int laneX(int lane) {
        return lane * (WIDTH / LANES) + 25;
    }

    void reset(int startSpeed) {
        objects.clear();
        player = new Car(1, HEIGHT - 110, Color.RED);
        baseSpeed = startSpeed;
        fuel = 100;
        lives = 3;
        nitro = score = combo = 0;
        nitroTime = safeTime = sinceSpawn = messageTime = 0;
    }

    // direction: -1 влево, 1 вправо
    void steer(int direction) {
        int newLane = player.lane + direction;
        if (newLane < 0 || newLane >= LANES) return;

        // Рискованный манёвр: ушли из полосы прямо перед машиной
        for (RoadObject o : objects) {
            if (o instanceof Car) {
                Car c = (Car) o;
                int gap = player.y - (c.y + 80);
                if (c.lane == player.lane && gap >= 0 && gap < 70) {
                    combo++;
                    score += 50 * combo;
                    nitro = Math.min(100, nitro + 25);
                    showMessage("РИСК! x" + combo);
                }
            }
        }
        player.lane = newLane;
    }

    void useNitro() {
        if (nitro == 100 && nitroTime == 0) {
            nitroTime = 150;
            showMessage("НИТРО!");
        }
    }

    private void showMessage(String text) {
        message = text;
        messageTime = 40;
    }

    boolean isOver() {
        return lives <= 0 || fuel <= 0;
    }

    // Один шаг игры
    void update() {
        int speed = baseSpeed + Math.min(6, score / 1500);
        if (nitroTime > 0) {
            speed += 7;
            nitroTime--;
            nitro = nitroTime * 100 / 150;
            if (nitroTime == 0) safeTime = 40; // короткая защита после нитро
        }
        if (safeTime > 0) safeTime--;
        if (messageTime > 0) messageTime--;

        fuel -= 0.12;
        score += nitroTime > 0 ? 2 : 1;
        lineOffset = (lineOffset + speed) % 60;

        // Машина плавно переезжает в нужную полосу
        int target = laneX(player.lane);
        player.x += Math.max(-20, Math.min(20, target - player.x));

        // Новый объект появляется через равные расстояния
        sinceSpawn += speed;
        if (sinceSpawn >= 190) {
            sinceSpawn = 0;
            int lane = random.nextInt(LANES);
            if (random.nextInt(6) == 0) {
                objects.add(new Fuel(lane, -90));
            } else {
                Color[] colors = {Color.BLUE, Color.ORANGE, Color.MAGENTA, Color.CYAN};
                objects.add(new Car(lane, -90, colors[random.nextInt(colors.length)]));
            }
        }

        // Идём с конца, чтобы безопасно удалять из списка
        for (int i = objects.size() - 1; i >= 0; i--) {
            RoadObject o = objects.get(i);
            o.move(speed);

            if (o.getBounds().intersects(player.getBounds())) {
                if (o instanceof Fuel) {
                    fuel = Math.min(100, fuel + 30);
                    showMessage("+ топливо");
                } else if (nitroTime > 0) {
                    score += 100;
                    showMessage("ТАРАН +100");
                } else if (safeTime == 0) {
                    lives--;
                    combo = 0;
                    safeTime = 60;
                    showMessage("АВАРИЯ!");
                } else {
                    continue; // пока защита, проезжаем сквозь машину
                }
                objects.remove(i);
            } else if (o.getBounds().y > HEIGHT) {
                objects.remove(i);
            }
        }
    }

    @Override
    protected void paintComponent(Graphics g) {
        super.paintComponent(g);

        g.setColor(Color.WHITE); // разметка
        for (int lane = 1; lane < LANES; lane++) {
            for (int y = lineOffset - 60; y < HEIGHT; y += 60) {
                g.fillRect(lane * (WIDTH / LANES) - 2, y, 4, 30);
            }
        }

        for (RoadObject o : objects) o.draw(g);

        if (nitroTime > 0) { // пламя
            g.setColor(Color.YELLOW);
            g.fillOval(player.x + 12, player.y + 78, 26, 30);
        }
        if (safeTime % 10 < 5) player.draw(g); // мигает после аварии

        if (messageTime > 0) {
            g.setColor(Color.YELLOW);
            g.setFont(new Font("SansSerif", Font.BOLD, 30));
            int w = g.getFontMetrics().stringWidth(message);
            g.drawString(message, (WIDTH - w) / 2, 200);
        }
    }
}

// Главное окно
public class RaceGame extends JFrame implements ActionListener {
    private final CardLayout cards = new CardLayout();
    private final JPanel root = new JPanel(cards);
    private final GamePanel game = new GamePanel();
    private final javax.swing.Timer timer = new javax.swing.Timer(20, this);

    private final JRadioButton easy = new JRadioButton("Легко", true);
    private final JRadioButton medium = new JRadioButton("Средне");
    private final JRadioButton hard = new JRadioButton("Сложно");

    private final JButton startButton = new JButton("Поехали!");
    private final JButton menuButton = new JButton("В меню");

    private final JLabel info = new JLabel();
    private final JLabel resultLabel = new JLabel("", SwingConstants.CENTER);
    private final JProgressBar fuelBar = new JProgressBar(0, 100);
    private final JProgressBar nitroBar = new JProgressBar(0, 100);
    private int record = 0;

    public RaceGame() {
        super("Гонки: на грани");
        setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE);

        root.add(createMenu(), "menu");
        root.add(createGameScreen(), "game");
        root.add(createResult(), "result");
        add(root);

        startButton.addActionListener(this);
        menuButton.addActionListener(this);
        bindKey("LEFT", () -> game.steer(-1));
        bindKey("A", () -> game.steer(-1));
        bindKey("RIGHT", () -> game.steer(1));
        bindKey("D", () -> game.steer(1));
        bindKey("SPACE", game::useNitro);

        pack();
        setResizable(false);
        setLocationRelativeTo(null);
    }

    // Привязывает клавишу к действию (работает при любом фокусе)
    private void bindKey(String key, Runnable action) {
        root.getInputMap(JComponent.WHEN_IN_FOCUSED_WINDOW)
                .put(KeyStroke.getKeyStroke(key), key);
        root.getActionMap().put(key, new AbstractAction() {
            @Override
            public void actionPerformed(ActionEvent e) {
                if (timer.isRunning()) action.run();
            }
        });
    }

    private JPanel createMenu() {
        JPanel panel = new JPanel(new GridLayout(6, 1));
        panel.setBorder(BorderFactory.createEmptyBorder(40, 40, 40, 40));
        panel.add(new JLabel("<html><h1>Гонки: на грани</h1></html>", SwingConstants.CENTER));
        panel.add(new JLabel("<html>Стрелки или A/D: руль. Пробел: нитро.<br>"
                + "Уворачивайся в последний момент, чтобы зарядить нитро.<br>"
                + "С нитро можно таранить. Не забывай про топливо!</html>"));
        ButtonGroup group = new ButtonGroup();
        for (JRadioButton b : new JRadioButton[]{easy, medium, hard}) {
            group.add(b);
            panel.add(b);
        }
        panel.add(startButton);
        return panel;
    }

    private JPanel createGameScreen() {
        JPanel panel = new JPanel(new BorderLayout());
        JPanel top = new JPanel(new GridLayout(3, 1));
        fuelBar.setStringPainted(true);
        nitroBar.setStringPainted(true);
        top.add(info);
        top.add(fuelBar);
        top.add(nitroBar);
        panel.add(top, BorderLayout.NORTH);
        panel.add(game, BorderLayout.CENTER);
        return panel;
    }

    private JPanel createResult() {
        JPanel panel = new JPanel(new BorderLayout());
        panel.add(resultLabel, BorderLayout.CENTER);
        panel.add(menuButton, BorderLayout.SOUTH);
        return panel;
    }

    // Вызывается кнопками и таймером
    @Override
    public void actionPerformed(ActionEvent e) {
        if (e.getSource() == startButton) {
            game.reset(easy.isSelected() ? 4 : medium.isSelected() ? 6 : 8);
            updateInfo();
            cards.show(root, "game");
            timer.start();
        } else if (e.getSource() == menuButton) {
            cards.show(root, "menu");
        } else if (e.getSource() == timer) {
            game.update();
            updateInfo();
            game.repaint();
            if (game.isOver()) finish();
        }
    }

    private void updateInfo() {
        info.setText("  Очки: " + game.score + "    Жизни: " + game.lives + "    Рекорд: " + record);
        fuelBar.setValue((int) game.fuel);
        fuelBar.setString("Топливо");
        nitroBar.setValue(game.nitro);
        nitroBar.setString(game.nitro == 100 ? "НИТРО: жми пробел!" : "Нитро");
    }

    private void finish() {
        timer.stop();
        String reason = game.fuel <= 0 ? "Кончилось топливо" : "Машина разбита";
        boolean newRecord = game.score > record;
        if (newRecord) record = game.score;
        resultLabel.setText("<html><div style='text-align:center'><h1>" + reason + "</h1>"
                + "<h2>Очки: " + game.score + "</h2>"
                + (newRecord ? "Новый рекорд!" : "Рекорд: " + record) + "</div></html>");
        cards.show(root, "result");
    }

    public static void main(String[] args) {
        SwingUtilities.invokeLater(() -> new RaceGame().setVisible(true));
    }
}
