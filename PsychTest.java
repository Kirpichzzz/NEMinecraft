import javax.swing.*;
import java.awt.*;
import java.awt.event.ActionEvent;
import java.awt.event.ActionListener;

// Свой интерфейс: всё, что умеет принимать ответы и выдавать результат
interface Test {
    int getQuestionCount();
    String getQuestion(int index);
    void setAnswer(int index, int points);
    int getAnswer(int index);
    String getResult();
    void reset();
}

// Тест на тип темперамента (реализует интерфейс Test)
class TemperamentTest implements Test {
    // Вопросы с чётными номерами (0, 2, 4...) - про общительность,
    // с нечётными (1, 3, 5...) - про эмоциональность
    private final String[] questions = {
        "Мне легко заговорить с незнакомым человеком",
        "Я часто переживаю из-за мелочей",
        "Мне нравятся шумные компании",
        "Моё настроение быстро меняется",
        "После общения с людьми я чувствую прилив сил",
        "Меня легко вывести из равновесия",
        "Я люблю быть в центре внимания",
        "Я долго вспоминаю свои ошибки",
        "Я быстро принимаю решения и начинаю действовать",
        "Перед важным событием я сильно волнуюсь"
    };

    // -1 означает, что ответа ещё нет
    private final int[] answers = new int[questions.length];

    TemperamentTest() {
        reset();
    }

    @Override
    public int getQuestionCount() {
        return questions.length;
    }

    @Override
    public String getQuestion(int index) {
        return questions[index];
    }

    @Override
    public void setAnswer(int index, int points) {
        answers[index] = points;
    }

    @Override
    public int getAnswer(int index) {
        return answers[index];
    }

    @Override
    public void reset() {
        for (int i = 0; i < answers.length; i++) {
            answers[i] = -1;
        }
    }

    @Override
    public String getResult() {
        int social = 0;
        int emotional = 0;
        for (int i = 0; i < answers.length; i++) {
            if (i % 2 == 0) {
                social += answers[i];
            } else {
                emotional += answers[i];
            }
        }

        // Максимум по каждой шкале: 5 вопросов * 3 балла = 15
        boolean extravert = social >= 8;
        boolean sensitive = emotional >= 8;

        String type;
        String description;
        if (extravert && !sensitive) {
            type = "Сангвиник";
            description = "Вы общительны, жизнерадостны и спокойно переносите трудности.";
        } else if (extravert) {
            type = "Холерик";
            description = "Вы энергичны и решительны, но бываете вспыльчивы.";
        } else if (!sensitive) {
            type = "Флегматик";
            description = "Вы спокойны, рассудительны и последовательны.";
        } else {
            type = "Меланхолик";
            description = "Вы чувствительны, вдумчивы и внимательны к деталям.";
        }

        return "<html><div style='text-align:center; width:380px'>"
                + "<h1>" + type + "</h1>"
                + "<p>" + description + "</p><br>"
                + "<p>Общительность: " + social + " из 15</p>"
                + "<p>Эмоциональность: " + emotional + " из 15</p><br>"
                + "<p><i>Это развлекательный тест, а не диагноз.</i></p>"
                + "</div></html>";
    }
}

// Главное окно. ActionListener - интерфейс для обработки нажатий кнопок
public class PsychTest extends JFrame implements ActionListener {
    private final Test test = new TemperamentTest();
    private int current = 0;

    private final CardLayout cards = new CardLayout();
    private final JPanel root = new JPanel(cards);

    private final JLabel numberLabel = new JLabel();
    private final JLabel questionLabel = new JLabel("", SwingConstants.CENTER);
    private final JLabel resultLabel = new JLabel("", SwingConstants.CENTER);
    private final JProgressBar progress = new JProgressBar();

    private final String[] options = {"Нет", "Скорее нет", "Скорее да", "Да"};
    private final JRadioButton[] radios = new JRadioButton[options.length];
    private final ButtonGroup group = new ButtonGroup();

    private final JButton startButton = new JButton("Начать тест");
    private final JButton backButton = new JButton("Назад");
    private final JButton nextButton = new JButton("Далее");
    private final JButton restartButton = new JButton("Пройти заново");

    public PsychTest() {
        super("Психологический тест");
        setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE);
        setSize(520, 420);
        setLocationRelativeTo(null);

        root.add(createStartPanel(), "start");
        root.add(createQuestionPanel(), "question");
        root.add(createResultPanel(), "result");
        add(root);

        startButton.addActionListener(this);
        backButton.addActionListener(this);
        nextButton.addActionListener(this);
        restartButton.addActionListener(this);
    }

    private JPanel createStartPanel() {
        JPanel panel = new JPanel(new BorderLayout());
        panel.setBorder(BorderFactory.createEmptyBorder(30, 30, 30, 30));
        JLabel title = new JLabel("<html><div style='text-align:center'>"
                + "<h1>Какой у вас темперамент?</h1>"
                + "<p>Ответьте на " + test.getQuestionCount() + " вопросов</p>"
                + "</div></html>", SwingConstants.CENTER);
        panel.add(title, BorderLayout.CENTER);
        JPanel bottom = new JPanel();
        bottom.add(startButton);
        panel.add(bottom, BorderLayout.SOUTH);
        return panel;
    }

    private JPanel createQuestionPanel() {
        JPanel panel = new JPanel(new BorderLayout(10, 10));
        panel.setBorder(BorderFactory.createEmptyBorder(20, 30, 20, 30));

        JPanel top = new JPanel(new GridLayout(2, 1, 0, 5));
        progress.setMaximum(test.getQuestionCount());
        top.add(numberLabel);
        top.add(progress);

        JPanel center = new JPanel(new GridLayout(options.length + 1, 1));
        questionLabel.setFont(new Font("SansSerif", Font.BOLD, 15));
        center.add(questionLabel);
        for (int i = 0; i < options.length; i++) {
            radios[i] = new JRadioButton(options[i]);
            group.add(radios[i]);
            center.add(radios[i]);
        }

        JPanel bottom = new JPanel();
        bottom.add(backButton);
        bottom.add(nextButton);

        panel.add(top, BorderLayout.NORTH);
        panel.add(center, BorderLayout.CENTER);
        panel.add(bottom, BorderLayout.SOUTH);
        return panel;
    }

    private JPanel createResultPanel() {
        JPanel panel = new JPanel(new BorderLayout());
        panel.add(resultLabel, BorderLayout.CENTER);
        JPanel bottom = new JPanel();
        bottom.add(restartButton);
        panel.add(bottom, BorderLayout.SOUTH);
        return panel;
    }

    // Этот метод вызывается при нажатии любой кнопки
    @Override
    public void actionPerformed(ActionEvent e) {
        Object source = e.getSource();

        if (source == startButton) {
            showQuestion();
            cards.show(root, "question");
        } else if (source == nextButton) {
            if (!saveAnswer()) {
                JOptionPane.showMessageDialog(this, "Выберите вариант ответа!");
                return;
            }
            if (current < test.getQuestionCount() - 1) {
                current++;
                showQuestion();
            } else {
                resultLabel.setText(test.getResult());
                cards.show(root, "result");
            }
        } else if (source == backButton) {
            saveAnswer();
            current--;
            showQuestion();
        } else if (source == restartButton) {
            test.reset();
            current = 0;
            cards.show(root, "start");
        }
    }

    // Запоминает выбранный ответ. Возвращает false, если ничего не выбрано
    private boolean saveAnswer() {
        for (int i = 0; i < radios.length; i++) {
            if (radios[i].isSelected()) {
                test.setAnswer(current, i);
                return true;
            }
        }
        return false;
    }

    private void showQuestion() {
        int count = test.getQuestionCount();
        numberLabel.setText("Вопрос " + (current + 1) + " из " + count);
        progress.setValue(current + 1);
        questionLabel.setText("<html><div style='text-align:center; width:340px'>"
                + test.getQuestion(current) + "</div></html>");

        group.clearSelection();
        int saved = test.getAnswer(current);
        if (saved >= 0) {
            radios[saved].setSelected(true);
        }

        backButton.setEnabled(current > 0);
        nextButton.setText(current == count - 1 ? "Результат" : "Далее");
    }

    public static void main(String[] args) {
        // Swing-окна нужно создавать в специальном потоке
        SwingUtilities.invokeLater(() -> new PsychTest().setVisible(true));
    }
}
