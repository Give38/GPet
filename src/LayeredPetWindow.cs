using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TaskbarCompanion
{
    sealed class LayeredPetWindow : NativeWindow, IDisposable
    {
        private const double DropProbability = 0.3;
        private const double WallGrabChance = 0.3;
        private const double CeilingGrabChance = 0.2;
        private const double IdleAnimChance = 0.3;
        private const double TurnChance = 0.1;
        private const double LandingFrameMs = 140.0;

        // Во сколько раз быстрее обычного питомец перемещается между
        // мониторами, когда включены «Промежуточные анимации».
        // Меняйте этот коэффициент: 1.0 — обычная скорость, 4.0 — вчетверо.
        private const double TravelSpeedFactor = 4.0;

        // Скорость лёгкого подскока вверх при переходе с панели задач
        // на пол под ней (включённые «Промежуточные анимации»).
        private const double TaskbarHopSpeed = 380.0;

        public event Action RightClicked;

        // Отладочные переключатели из окружения (в обычной работе не задаются).
        private static readonly bool DebugEnabled =
            Environment.GetEnvironmentVariable("COMPANION_DEBUG_LOG") != null;
        private static readonly bool Frozen =
            Environment.GetEnvironmentVariable("COMPANION_FREEZE") != null;

        private PetProfile profile;
        private readonly AppConfig config;
        private readonly Random random = new Random();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private Timer timer;

        private Rectangle work;
        private Rectangle screenBounds;
        private Screen currentScreen;
        private IntPtr gameWindow = IntPtr.Zero;
        private bool gameFullscreen;
        private bool gameHidden;
        private double lastGameCheck = -100000.0;
        private double dpiScale = 1.0;
        private double scale = 1.0;
        private int width;
        private int height;

        private double x;
        private double y;
        private double direction = 1;

        private string mode = "stand";
        private string anim = "stand";
        private double animStart;
        private bool staticPose;
        private int staticFrame;
        private double nextDecision;
        private double stateUntil;
        private bool pendingGreet;

        private double moveStart;
        private double moveEnd;
        private double moveX0;
        private double moveY0;
        private double moveX1;
        private double moveY1;

        private bool dragging;
        private int grabX;
        private int grabY;
        private double dragDownTime;
        private double dragTravel;
        private string dragStartMode = "stand";
        private string dragStartAnim = "stand";
        private Point lastMovePoint;
        private double lastMoveTime;
        private double velocityX;
        private double velocityY;

        private double flyVx;
        private double flyVy;
        private bool bounced;
        private double lastTickMs = -1;
        private double lastWorkCheck;
        private double lastProgress;
        private string lastWatchMode;
        private double lastWatchX = double.NaN;
        private double lastWatchY = double.NaN;

        private bool menuPaused;
        private bool gamePaused;
        private bool pauseActive;
        private double pauseStart;

        // Перемещение между мониторами («Промежуточные анимации»).
        private bool traveling;
        private int travelTarget = -1;
        private List<TravelLeg> travelLegs;
        private int travelIndex;
        private bool travelLegActive;
        private double travelStart;
        private double travelEnd;

        private sealed class TravelLeg
        {
            public string Kind;   // walk, climb, crawl, fall, land
            public int EndScreen;
            public double X0;
            public double Y0;
            public double X1;
            public double Y1;
            public double Dir;
        }

        // Окна программ, по которым можно лазать и на которых можно стоять.
        private sealed class WindowPlatform
        {
            public IntPtr Hwnd;
            public Rectangle Bounds;
        }

        private readonly List<WindowPlatform> windowPlatforms =
            new List<WindowPlatform>();
        private double lastWindowScan = -100000.0;
        private IntPtr attachedWindow = IntPtr.Zero;
        private string attachedSurface = ""; // "top"
        private Rectangle attachedBounds;
        private double attachedOffsetX;
        private double attachedOffsetY;
        private double lastWindowClimb = -100000.0;
        private IntPtr climbingWindow = IntPtr.Zero;
        private int climbingStage;
        private bool climbingFromLeft;
        private double lastOcclusionCheck = -100000.0;
        private IntPtr ignoredLandingWindow = IntPtr.Zero;
        private double ignoredLandingUntil = -100000.0;

        private IntPtr screenDc = IntPtr.Zero;
        private IntPtr memDc = IntPtr.Zero;
        private IntPtr dib = IntPtr.Zero;
        private IntPtr oldBitmap = IntPtr.Zero;
        private Bitmap surface;
        private Graphics graphics;
        private ImageAttributes imageAttributes;

        private int lastFrame = -1;
        private bool lastFlip;
        private string lastAnimKey;
        private bool lastRedraw = true;
        private int lastUlwX = int.MinValue;
        private int lastUlwY = int.MinValue;
        private int lastUlwW = -1;
        private int lastUlwH = -1;
        private double lastTopmostAssert;

        public LayeredPetWindow(PetProfile profile, AppConfig config)
        {
            this.profile = profile;
            this.config = config;

            ResolveScreen();
            ApplyScale();

            x = random.Next(40, Math.Max(41, work.Width - width - 40));
            y = work.Height - height;

            // Отладочная привязка стартовой позиции (не описана в интерфейсе).
            string startX = Environment.GetEnvironmentVariable("COMPANION_START_X");
            string startY = Environment.GetEnvironmentVariable("COMPANION_START_Y");
            double parsed;
            if (!string.IsNullOrEmpty(startX) &&
                double.TryParse(startX, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out parsed))
                x = parsed;
            if (!string.IsNullOrEmpty(startY) &&
                double.TryParse(startY, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out parsed))
                y = parsed;

            ClampToWork();

            CreateNativeHandle();
            ApplyZOrder();

            InitSurface();

            mode = "stand";
            anim = "stand";
            animStart = Now;
            nextDecision = Now + 1200;

            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);

            timer = new Timer();
            timer.Interval = 15;
            timer.Tick += OnTick;
            timer.Start();

            Present(Now);
        }

        private double Now
        {
            get { return clock.Elapsed.TotalMilliseconds; }
        }

        private double SpeedPxPerMs
        {
            get
            {
                double speed = config.Speed > 0 ? config.Speed : 7;
                return (speed / 100.0) * scale;
            }
        }

        private int ScreenX
        {
            get { return work.Left + (int)Math.Round(x); }
        }

        private int ScreenY
        {
            get { return work.Top + (int)Math.Round(y); }
        }

        private void CreateNativeHandle()
        {
            IntPtr hwnd = Native.CreateWindowEx(
                Native.WS_EX_LAYERED | Native.WS_EX_TOPMOST |
                Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
                "STATIC", "Give Pet", Native.WS_POPUP,
                work.Left + (int)Math.Round(x),
                work.Top + (int)Math.Round(y),
                width, height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
                throw new InvalidOperationException("Не удалось создать окно питомца.");

            AssignHandle(hwnd);
        }

        public void LoadProfile(PetProfile newProfile)
        {
            CancelTravel("смена модели");
            DetachWindow(false);

            double centerX = x + width / 2.0;
            double bottom = y + height;

            DestroySurface();
            profile = newProfile;
            ApplyScale();

            x = centerX - width / 2.0;
            y = bottom - height;
            ClampToWork();

            try
            {
                InitSurface();
            }
            catch (Exception ex)
            {
                DebugLog("InitSurface failed: " + ex.Message);
            }

            // Не сбрасываем «Всегда позади» на HWND_TOPMOST при смене
            // модели: порядок окон должен соответствовать настройке.
            ApplyZOrder();

            dragStartMode = "stand";
            dragStartAnim = "stand";

            direction = 1;
            mode = "stand";
            anim = "stand";
            animStart = Now;
            staticPose = false;
            pendingGreet = false;
            nextDecision = Now + 1500.0;

            Present(Now);
        }

        public void SetScale(double userScale)
        {
            if (userScale <= 0)
                userScale = 1.0;

            CancelTravel("смена размера");
            DetachWindow(false);

            double centerX = x + width / 2.0;
            double bottom = y + height;

            config.Scale = userScale;
            DestroySurface();
            ApplyScale();

            x = centerX - width / 2.0;
            y = bottom - height;
            ClampToWork();

            try
            {
                InitSurface();
            }
            catch (Exception ex)
            {
                DebugLog("InitSurface failed: " + ex.Message);
            }

            Present(Now);
        }

        public void SetScreen(int index)
        {
            Screen[] screens = Screen.AllScreens;
            if (index < 0 || index >= screens.Length)
                return;

            // Ориентируемся на фактический экран окна: во время
            // промежуточной анимации он может отличаться от config.Screen.
            int actual = ScreenIndexAtWindow();
            if (index == actual)
            {
                if (traveling)
                {
                    CancelTravel("выбран текущий экран");
                    SettleAfterTravel();
                    Present(Now);
                }
                if (config.Screen != index)
                {
                    config.Screen = index;
                    SaveConfigQuietly();
                }
                return;
            }

            // Уже идём туда — не начинаем маршрут заново.
            if (traveling && index == travelTarget)
                return;

            if (config.TravelAnimations && StartTravel(index))
                return;

            InstantScreen(index);
        }

        private void InstantScreen(int index)
        {
            CancelTravel("мгновенная смена экрана");
            DetachWindow(false);

            Screen[] screens = Screen.AllScreens;
            if (index < 0 || index >= screens.Length)
                return;

            bool wasTop = y <= 6.0 * scale;

            config.Screen = index;
            currentScreen = screens[index];
            screenBounds = currentScreen.Bounds;
            work = AreaOf(currentScreen);

            // Переносим питомца на выбранный монитор и сразу ставим
            // на поверхность, чтобы он не завис в воздухе.
            double maxX = Math.Max(0, work.Width - width);
            if (x < 0) x = 0;
            else if (x > maxX) x = maxX;
            y = wasTop ? 0 : Math.Max(0, work.Height - height);

            mode = "stand";
            SetAnim("stand");
            // Сразу выбираем действие для новой поверхности: ходить,
            // ползти по потолку или сесть, но уже не висеть в воздухе.
            Decide(Now);
            lastRedraw = true;
            ApplyZOrder();
            Present(Now);
        }

        private int ScreenIndexAtWindow()
        {
            Point center = new Point(ScreenX + width / 2, ScreenY + height / 2);
            Screen screen = Screen.FromPoint(center);
            return IndexOfScreen(Screen.AllScreens, screen.DeviceName);
        }

        private void SaveConfigQuietly()
        {
            try
            {
                config.Save();
            }
            catch
            {
            }
        }

        private void SettleAfterTravel()
        {
            double floor = work.Height - height;
            if (y >= floor - 0.5)
                SetStand();
            else
                StartFall(Now);
        }

        // ---- Переход между мониторами с промежуточными анимациями ----

        private bool StartTravel(int target)
        {
            CancelTravel("новый маршрут");
            DetachWindow(false);

            List<TravelLeg> legs = BuildTravelPlan(target);
            if (legs == null || legs.Count == 0)
            {
                DebugLog("travel unavailable -> screen " + target);
                return false;
            }

            StartTravelLegs(legs, target, "travel start -> screen " + target);
            return true;
        }

        private void StartTravelLegs(List<TravelLeg> legs, int target,
            string label)
        {
            traveling = true;
            travelTarget = target;
            travelLegs = legs;
            travelIndex = 0;
            travelLegActive = false;
            config.Screen = target;

            StringBuilder log = new StringBuilder();
            log.Append(label + ":");
            for (int i = 0; i < legs.Count; i++)
            {
                log.Append(" [");
                log.Append(legs[i].Kind);
                log.Append(" " + Math.Round(legs[i].X0) + "," +
                    Math.Round(legs[i].Y0) + "->" + Math.Round(legs[i].X1) +
                    "," + Math.Round(legs[i].Y1) + " s" +
                    legs[i].EndScreen);
                log.Append("]");
            }
            DebugLog(log.ToString());
        }

        private List<TravelLeg> BuildTravelPlan(int target)
        {
            Screen[] screens = Screen.AllScreens;
            int from = ScreenIndexAtWindow();
            if (from < 0 || from >= screens.Length)
                from = config.Screen;
            if (from < 0 || from >= screens.Length || from == target)
                return null;

            List<int> route = FindScreenRoute(screens, from, target);
            if (route == null || route.Count < 2)
                return null;

            List<TravelLeg> legs = new List<TravelLeg>();
            double px = ScreenX;
            double py = ScreenY;
            int cur = from;
            string surface = SurfaceState(cur, px, py);

            for (int step = 1; step < route.Count; step++)
            {
                int next = route[step];
                Rectangle curBounds = screens[cur].Bounds;
                Rectangle nextBounds = screens[next].Bounds;
                Rectangle curWork = AreaOf(screens[cur]);
                Rectangle nextWork = AreaOf(screens[next]);
                double floorCur = curWork.Bottom - height;
                double floorNext = nextWork.Bottom - height;

                bool vertical;
                int dir = HopDirection(curBounds, nextBounds, out vertical);

                if (!vertical)
                {
                    // Стык с соседним монитором и разница высот полов.
                    double seamX = dir > 0
                        ? nextBounds.Left
                        : nextBounds.Right - width;
                    double stepY = floorNext - floorCur;

                    if (stepY < -0.5)
                    {
                        // Соседний монитор выше: лезем по видимому краю
                        // своего (нижнего) монитора, а на нужной высоте
                        // переходим на соседний, а не карабкаемся в
                        // невидимой зоне над ним.
                        double climbX = dir > 0
                            ? curWork.Right - width
                            : curWork.Left;
                        double tol = 6.0 * scale;

                        bool onNeededWall =
                            (dir > 0 && surface == "wall-r") ||
                            (dir < 0 && surface == "wall-l");
                        bool onNeededCeiling =
                            surface == "ceiling" &&
                            Math.Abs(px - climbX) <= tol;

                        if (onNeededWall || onNeededCeiling)
                        {
                            // Уже ползём по нужному краю — не спрыгиваем,
                            // а продолжаем подъём к цели.
                        }
                        else if (surface == "ceiling")
                        {
                            // По потолку доползаем до нужного края.
                            if (Math.Abs(climbX - px) > 0.5)
                            {
                                double crawlDir = climbX >= px ? 1 : -1;
                                AddLeg(legs, "crawl", px, py, climbX, py,
                                    cur, crawlDir);
                                px = climbX;
                            }
                        }
                        else
                        {
                            // На полу, чужой стене или в воздухе —
                            // сначала спускаемся на пол и идём к краю.
                            if (surface != "floor")
                            {
                                AddFall(legs, px, py, floorCur, cur);
                                py = floorCur;
                                surface = "floor";
                            }
                            if (Math.Abs(climbX - px) > 0.5)
                            {
                                double walkDir = climbX >= px ? 1 : -1;
                                AddLeg(legs, "walk", px, py, climbX,
                                    floorCur, cur, walkDir);
                                px = climbX;
                                py = floorCur;
                            }
                        }

                        if (Math.Abs(floorNext - py) > 0.5)
                        {
                            AddLeg(legs, "climb", px, py, px, floorNext,
                                cur, dir);
                        }
                        py = floorNext;

                        if (Math.Abs(seamX - px) > 0.5)
                        {
                            AddLeg(legs, "walk", px, py, seamX, floorNext,
                                next, dir);
                            px = seamX;
                        }
                    }
                    else
                    {
                        // Полы на одной высоте или соседний монитор
                        // ниже: идём по полу до стыка (и падаем на пол
                        // соседа, если он ниже).
                        if (surface != "floor")
                        {
                            AddFall(legs, px, py, floorCur, cur);
                            py = floorCur;
                            surface = "floor";
                        }

                        if (Math.Abs(seamX - px) > 0.5)
                        {
                            double walkDir = seamX >= px ? 1 : -1;
                            AddLeg(legs, "walk", px, py, seamX, floorCur,
                                next, walkDir);
                            px = seamX;
                            py = floorCur;
                        }

                        if (stepY > 0.5)
                        {
                            AddFall(legs, px, py, floorNext, next);
                            py = floorNext;
                        }
                    }

                    surface = "floor";
                    cur = next;
                    continue;
                }

                // По вертикали — через ближайший боковой край (стену).
                bool edgeLeft;
                double edgeX;
                if (surface == "wall-l" || surface == "wall-r")
                {
                    edgeLeft = surface == "wall-l";
                    edgeX = edgeLeft ? curWork.Left : curWork.Right - width;
                }
                else if (surface == "ceiling")
                {
                    edgeX = NearestEdgeX(px, curWork, nextWork, out edgeLeft);
                    if (Math.Abs(edgeX - px) > 0.5)
                    {
                        double crawlDir = edgeX >= px ? 1 : -1;
                        AddLeg(legs, "crawl", px, py, edgeX, py, cur,
                            crawlDir);
                        px = edgeX;
                    }
                }
                else
                {
                    if (surface != "floor")
                    {
                        AddFall(legs, px, py, floorCur, cur);
                        py = floorCur;
                        surface = "floor";
                    }
                    edgeX = NearestEdgeX(px, curWork, nextWork, out edgeLeft);
                    if (Math.Abs(edgeX - px) > 0.5)
                    {
                        double walkDir = edgeX >= px ? 1 : -1;
                        AddLeg(legs, "walk", px, py, edgeX, floorCur, cur,
                            walkDir);
                        px = edgeX;
                    }
                }

                double climbDir = edgeLeft ? -1 : 1;
                AddLeg(legs, "climb", px, py, px, floorNext, next, climbDir);
                py = floorNext;
                surface = "floor";
                cur = next;
            }

            return legs;
        }

        private static void AddLeg(List<TravelLeg> legs, string kind,
            double x0, double y0, double x1, double y1, int endScreen,
            double dir)
        {
            TravelLeg leg = new TravelLeg();
            leg.Kind = kind;
            leg.X0 = x0;
            leg.Y0 = y0;
            leg.X1 = x1;
            leg.Y1 = y1;
            leg.EndScreen = endScreen;
            leg.Dir = dir;
            legs.Add(leg);
        }

        private void AddFall(List<TravelLeg> legs, double px, double py,
            double floorY, int screen)
        {
            if (py >= floorY - 0.5)
                return;

            AddLeg(legs, "fall", px, py, px, floorY, screen, 0);
            AnimClip clip = profile.Get("fall");
            if (clip != null && clip.Count > 1)
                AddLeg(legs, "land", px, floorY, px, floorY, screen, 0);
        }

        private double NearestEdgeX(double px, Rectangle curWork,
            Rectangle nextWork, out bool left)
        {
            double leftX = curWork.Left;
            double rightX = curWork.Right - width;

            bool leftOk = leftX + width > nextWork.Left &&
                          leftX < nextWork.Right;
            bool rightOk = rightX + width > nextWork.Left &&
                           rightX < nextWork.Right;

            double dLeft = Math.Abs(px - leftX);
            double dRight = Math.Abs(px - rightX);

            if (leftOk && !rightOk)
            {
                left = true;
                return leftX;
            }
            if (rightOk && !leftOk)
            {
                left = false;
                return rightX;
            }
            if (dLeft <= dRight)
            {
                left = true;
                return leftX;
            }
            left = false;
            return rightX;
        }

        private static int HopDirection(Rectangle a, Rectangle b,
            out bool vertical)
        {
            if (a.Right == b.Left)
            {
                vertical = false;
                return 1;
            }
            if (a.Left == b.Right)
            {
                vertical = false;
                return -1;
            }
            if (a.Bottom == b.Top)
            {
                vertical = true;
                return 1;
            }
            vertical = true;
            return -1;
        }

        private static bool ScreensAdjacent(Rectangle a, Rectangle b)
        {
            if ((a.Right == b.Left || b.Right == a.Left) &&
                Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > 0)
                return true;
            if ((a.Bottom == b.Top || b.Bottom == a.Top) &&
                Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 0)
                return true;
            return false;
        }

        private static List<int> FindScreenRoute(Screen[] screens, int from,
            int to)
        {
            if (from == to)
                return null;

            int count = screens.Length;
            int[] prev = new int[count];
            bool[] seen = new bool[count];
            for (int i = 0; i < count; i++)
                prev[i] = -1;
            seen[from] = true;

            Queue<int> queue = new Queue<int>();
            queue.Enqueue(from);

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                for (int i = 0; i < count; i++)
                {
                    if (i == cur || seen[i])
                        continue;
                    if (!ScreensAdjacent(screens[cur].Bounds,
                            screens[i].Bounds))
                        continue;
                    seen[i] = true;
                    prev[i] = cur;
                    if (i == to)
                    {
                        List<int> path = new List<int>();
                        int node = to;
                        while (node != -1)
                        {
                            path.Add(node);
                            node = prev[node];
                        }
                        path.Reverse();
                        return path;
                    }
                    queue.Enqueue(i);
                }
            }

            return null;
        }

        private string SurfaceState(int index, double px, double py)
        {
            Screen[] screens = Screen.AllScreens;
            if (index < 0 || index >= screens.Length)
                return "floor";

            Rectangle w = AreaOf(screens[index]);
            double tol = 6.0 * scale;
            if (py >= w.Bottom - height - tol)
                return "floor";
            if (py <= w.Top + tol)
                return "ceiling";
            if (px <= w.Left + tol)
                return "wall-l";
            if (px + width >= w.Right - tol)
                return "wall-r";
            return "air";
        }

        private void UpdateTravel(double now)
        {
            if (travelLegs == null)
            {
                FinishTravel();
                return;
            }

            int guard = 0;
            while (guard++ < 100)
            {
                if (!travelLegActive)
                {
                    if (travelIndex >= travelLegs.Count)
                    {
                        FinishTravel();
                        return;
                    }
                    BeginTravelLeg(now);
                    travelLegActive = true;
                }

                if (now < travelEnd)
                    break;

                ApplyLegEnd(travelLegs[travelIndex]);
                travelIndex++;
                travelLegActive = false;
            }

            if (!travelLegActive || travelIndex >= travelLegs.Count)
                return;

            TravelLeg leg = travelLegs[travelIndex];
            double duration = travelEnd - travelStart;
            double t = duration <= 0.0 ? 1.0 : (now - travelStart) / duration;
            if (t < 0) t = 0;
            if (t > 1) t = 1;

            double sx;
            double sy;
            if (leg.Kind == "fall")
            {
                // Та же физика, что и в обычном падении: ускорение вниз.
                double dy = leg.Y1 - leg.Y0;
                sx = leg.X0;
                sy = leg.Y0 + dy * t * t;
            }
            else
            {
                sx = leg.X0 + (leg.X1 - leg.X0) * t;
                sy = leg.Y0 + (leg.Y1 - leg.Y0) * t;
            }

            x = sx - work.Left;
            y = sy - work.Top;
        }

        private void BeginTravelLeg(double now)
        {
            TravelLeg leg = travelLegs[travelIndex];

            travelStart = now;
            double duration = 0.0;

            if (leg.Kind == "fall")
            {
                double dy = Math.Max(0.0, leg.Y1 - leg.Y0);
                double gravity = 2600.0 * scale;
                if (dy > 0.5 && gravity > 0.0)
                    duration = Math.Sqrt(2.0 * dy / gravity) * 1000.0;
            }
            else if (leg.Kind == "land")
            {
                AnimClip clip = profile.Get("fall");
                duration = clip != null
                    ? clip.LandingDurationMs(LandingFrameMs)
                    : 0.0;
            }
            else
            {
                double dx = leg.X1 - leg.X0;
                double dy = leg.Y1 - leg.Y0;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                double speed = SpeedPxPerMs * TravelSpeedFactor;
                if (distance > 0.5 && speed > 0.0)
                    duration = distance / speed;
            }

            travelEnd = now + duration;

            if (leg.Kind == "land")
            {
                mode = "land";
                SetAnim("fall");
            }
            else
            {
                mode = leg.Kind;
                string animName = leg.Kind;
                if (profile.Get(animName) == null)
                    animName = profile.Get("walk") != null ? "walk" : "stand";
                SetAnim(animName);
            }

            if (leg.Dir != 0)
                direction = leg.Dir;

            lastRedraw = true;
        }

        private void ApplyLegEnd(TravelLeg leg)
        {
            Screen[] screens = Screen.AllScreens;
            Screen screen = null;
            if (leg.EndScreen >= 0 && leg.EndScreen < screens.Length)
                screen = screens[leg.EndScreen];
            if (screen == null)
            {
                Point point = new Point((int)Math.Round(leg.X1),
                    (int)Math.Round(leg.Y1 + height / 2.0));
                screen = Screen.FromPoint(point);
            }

            currentScreen = screen;
            screenBounds = screen.Bounds;
            work = AreaOf(screen);
            x = leg.X1 - work.Left;
            y = leg.Y1 - work.Top;
            lastRedraw = true;
        }

        private void FinishTravel()
        {
            int target = travelTarget;
            double absX = work.Left + x;
            double absY = work.Top + y;

            traveling = false;
            travelLegActive = false;
            travelLegs = null;
            travelIndex = 0;
            travelTarget = -1;

            Screen[] screens = Screen.AllScreens;
            if (target >= 0 && target < screens.Length)
            {
                currentScreen = screens[target];
                screenBounds = currentScreen.Bounds;
                work = AreaOf(currentScreen);
                config.Screen = target;
            }

            x = absX - work.Left;
            y = absY - work.Top;
            ClampToWork();

            double floor = work.Height - height;
            if (y < floor - 0.5)
            {
                // Пол успел измениться во время перехода (например,
                // переключили панель задач) — сразу падаем на него.
                StartFall(Now);
            }
            else
            {
                mode = "stand";
                SetAnim("stand");
                nextDecision = Now + 2000.0 + random.Next(0, 1000);
            }
            DebugLog("travel done screen=" + target + " x=" +
                Math.Round(x) + " y=" + Math.Round(y));
            SaveConfigQuietly();
            lastRedraw = true;
            Present(Now);
        }

        private void CancelTravel(string reason)
        {
            if (!traveling)
                return;

            int absX = ScreenX;
            int absY = ScreenY;
            Point center = new Point(absX + width / 2, absY + height / 2);
            Screen screen = Screen.FromPoint(center);
            Screen[] screens = Screen.AllScreens;
            int index = IndexOfScreen(screens, screen.DeviceName);

            traveling = false;
            travelLegActive = false;
            travelLegs = null;
            travelIndex = 0;
            travelTarget = -1;

            currentScreen = screen;
            screenBounds = screen.Bounds;
            work = AreaOf(screen);
            x = absX - work.Left;
            y = absY - work.Top;
            if (index >= 0)
                config.Screen = index;

            DebugLog("travel cancel: " + reason);
            SaveConfigQuietly();
            lastRedraw = true;
        }

        // Переключение «Ходить по панели задач». Если персонаж на полу и
        // включены «Промежуточные анимации», переходим на новую высоту
        // пола плавно; если он лезет по стене/потолку или падает — не
        // сбиваем действие и сохраняем абсолютную позицию.
        public void ApplyWalkOnTaskbarChange()
        {
            Rectangle oldWork = work;
            Rectangle newWork = AreaOf(currentScreen);

            if (newWork == oldWork)
            {
                ApplyZOrder();
                Present(Now);
                return;
            }

            bool bottomOnly =
                oldWork.Left == newWork.Left &&
                oldWork.Top == newWork.Top &&
                oldWork.Width == newWork.Width &&
                newWork.Bottom != oldWork.Bottom;

            if (traveling)
            {
                if (bottomOnly)
                {
                    // Маршрут между мониторами не прерываем: он использует
                    // абсолютные координаты, а новая область применится
                    // при завершении перехода.
                    ApplyZOrder();
                    Present(Now);
                    return;
                }
                CancelTravel("смена настроек");
                work = newWork;
                RebaseAfterWorkChange(oldWork);
                lastRedraw = true;
                ApplyZOrder();
                Present(Now);
                return;
            }

            double tol = 5.0 * scale;
            bool onFloor = y + height >= oldWork.Height - tol;
            bool surfaceMove = mode == "climb" || mode == "crawl";
            bool floorState = onFloor && !surfaceMove &&
                              mode != "fall" && mode != "drag";

            if (bottomOnly && floorState)
            {
                if (config.TravelAnimations &&
                    TryStartTaskbarTransition(oldWork, newWork))
                {
                    lastRedraw = true;
                    ApplyZOrder();
                    Present(Now);
                    return;
                }

                // Без «Промежуточных анимаций» — как раньше, сразу на пол.
                work = newWork;
                RebaseAfterWorkChange(oldWork);
                lastRedraw = true;
                ApplyZOrder();
                Present(Now);
                return;
            }

            if (bottomOnly)
            {
                // Персонаж не на полу (карабкается, ползёт по потолку или
                // падает) — продолжаем текущее действие как есть.
                int absX = ScreenX;
                int absY = ScreenY;
                work = newWork;
                x = absX - work.Left;
                y = absY - work.Top;
                lastRedraw = true;
                ApplyZOrder();
                Present(Now);
                return;
            }

            work = newWork;
            RebaseAfterWorkChange(oldWork);
            lastRedraw = true;
            ApplyZOrder();
            Present(Now);
        }

        private bool TryStartTaskbarTransition(Rectangle oldWork,
            Rectangle newWork)
        {
            Screen[] screens = Screen.AllScreens;
            int index = IndexOfScreen(screens, currentScreen.DeviceName);
            if (index < 0)
                index = config.Screen;
            if (index < 0 || index >= screens.Length)
                return false;

            double oldFloor = oldWork.Bottom - height;
            double newFloor = newWork.Bottom - height;

            if (newFloor < oldFloor)
            {
                // Были под панелью задач — идём к ближайшему краю экрана
                // и карабкаемся до уровня панели задач.
                double px = ScreenX;
                double py = oldFloor;
                double leftX = oldWork.Left;
                double rightX = oldWork.Right - width;
                bool edgeLeft = Math.Abs(px - leftX) <= Math.Abs(px - rightX);
                double edgeX = edgeLeft ? leftX : rightX;

                List<TravelLeg> legs = new List<TravelLeg>();
                if (Math.Abs(edgeX - px) > 0.5)
                {
                    AddLeg(legs, "walk", px, py, edgeX, py, index,
                        edgeX >= px ? 1 : -1);
                }
                if (Math.Abs(newFloor - py) > 0.5)
                {
                    AddLeg(legs, "climb", edgeX, py, edgeX, newFloor, index,
                        edgeLeft ? -1 : 1);
                }
                if (legs.Count == 0)
                    return false;

                work = newWork;
                StartTravelLegs(legs, index, "taskbar travel up");
                return true;
            }

            if (newFloor > oldFloor)
            {
                // Были на панели задач — слегка подпрыгиваем и спрыгиваем
                // на пол под ней.
                int absX = ScreenX;
                int absY = ScreenY;
                work = newWork;
                x = absX - work.Left;
                y = absY - work.Top;

                pendingGreet = false;
                mode = "fall";
                SetAnim("jump");
                flyVx = 0;
                flyVy = -TaskbarHopSpeed * scale;
                bounced = false;
                lastRedraw = true;
                DebugLog("taskbar travel down: hop from y=" + Math.Round(y));
                return true;
            }

            return false;
        }

        public void ApplySettings()
        {
            CancelTravel("смена настроек");

            if (!config.AlwaysOnTop)
            {
                gameWindow = IntPtr.Zero;
                gameFullscreen = false;
                if (gameHidden)
                {
                    gameHidden = false;
                    Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                }
                lastGameCheck = -100000.0;
            }

            Rectangle area = AreaOf(currentScreen);
            if (area != work)
            {
                Rectangle oldWork = work;
                work = area;
                RebaseAfterWorkChange(oldWork);
                lastRedraw = true;
            }
            ApplyZOrder();
            Present(Now);
        }

        private Rectangle AreaOf(Screen screen)
        {
            // «Ходить по панели задач» — стоим на верхней кромке панели,
            // иначе спускаемся к самому низу экрана и перекрываем её.
            return config.WalkOnTaskbar ? screen.WorkingArea : screen.Bounds;
        }

        public void SetWindowIcon(Icon icon)
        {
            if (icon == null || Handle == IntPtr.Zero)
                return;

            Native.SendMessage(Handle, Native.WM_SETICON, (IntPtr)0, icon.Handle);
            Native.SendMessage(Handle, Native.WM_SETICON, (IntPtr)1, icon.Handle);
        }

        private static void DebugLog(string message)
        {
            if (!DebugEnabled)
                return;
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "gpet-debug.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + message +
                    Environment.NewLine);
            }
            catch
            {
            }
        }

        public void Greet()
        {
            pendingGreet = false;
            DebugLog("Greet: mode=" + mode + " dragging=" + dragging);
            if (dragging)
                return;

            AnimClip clip = profile.Get("greet");
            mode = "greet";
            SetAnim("greet");
            double duration = clip != null ? clip.DurationMs : 1000.0;
            stateUntil = Now + Math.Max(700.0, duration);
            Present(Now);
        }

        public void Pause(bool on)
        {
            menuPaused = on;
            UpdatePauseState();
        }

        // Аварийный сброс: снимает зависшие паузы/перетаскивание,
        // пересоздаёт поверхность и возвращает окно на передний план.
        public void ResetState()
        {
            DebugLog("reset state");

            traveling = false;
            travelLegActive = false;
            travelLegs = null;
            travelIndex = 0;
            travelTarget = -1;

            attachedWindow = IntPtr.Zero;
            attachedSurface = "";
            climbingWindow = IntPtr.Zero;
            climbingStage = 0;
            ignoredLandingWindow = IntPtr.Zero;
            ignoredLandingUntil = -100000.0;
            lastOcclusionCheck = -100000.0;
            windowPlatforms.Clear();
            lastWindowScan = -100000.0;
            lastWindowClimb = -100000.0;

            menuPaused = false;
            gamePaused = false;
            pauseActive = false;
            dragging = false;
            pendingGreet = false;
            gameWindow = IntPtr.Zero;
            gameFullscreen = false;

            if (gameHidden)
            {
                gameHidden = false;
                Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            }

            lastGameCheck = -100000.0;
            lastWorkCheck = -100000.0;
            lastTickMs = Now;
            lastRedraw = true;

            DestroySurface();
            try
            {
                InitSurface();
            }
            catch (Exception ex)
            {
                DebugLog("reset surface failed: " + ex.Message);
            }

            if (Handle != IntPtr.Zero)
            {
                Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                Native.ValidateRect(Handle, IntPtr.Zero);
            }

            // Остаёмся на том мониторе, где окно сейчас, и заново
            // привязываем координаты к его рабочей области.
            Point center = new Point(ScreenX + width / 2, ScreenY + height / 2);
            Screen screen = Screen.FromPoint(center);
            currentScreen = screen;
            screenBounds = screen.Bounds;
            work = AreaOf(screen);
            x = center.X - work.Left - width / 2.0;
            y = center.Y - work.Top - height / 2.0;
            ClampToWork();
            int screenIndex = IndexOfScreen(Screen.AllScreens,
                screen.DeviceName);
            if (screenIndex >= 0)
                config.Screen = screenIndex;
            SaveConfigQuietly();
            ApplyZOrder();

            double floor = work.Height - height;
            if (y < floor - 0.5)
                StartFall(Now);
            else
                SetStand();

            Present(Now);
        }

        private void SetGamePaused(bool on)
        {
            gamePaused = on;
            UpdatePauseState();
        }

        private void UpdatePauseState()
        {
            // Несколько источников паузы (меню, игровой режим) не должны
            // сдвигать таймеры дважды — считаем общую паузу один раз.
            bool active = menuPaused || gamePaused;
            if (active == pauseActive)
                return;

            if (active)
            {
                pauseActive = true;
                pauseStart = Now;
                DebugLog("pause on");
                return;
            }

            double now = Now;
            double delta = now - pauseStart;
            pauseActive = false;

            animStart += delta;
            nextDecision += delta;
            stateUntil += delta;
            moveStart += delta;
            moveEnd += delta;
            if (traveling && travelLegActive)
            {
                travelStart += delta;
                travelEnd += delta;
            }

            // Страховка: не оставляем таймеры в далёком будущем.
            if (nextDecision > now + 10000.0)
                nextDecision = now + 2500.0;
            if (stateUntil > now + 15000.0)
                stateUntil = now + 5000.0;
            if (moveEnd > now + 60000.0)
                moveEnd = now + 1000.0;

            lastTickMs = now;
            DebugLog("pause off delta=" + Math.Round(delta));
            Present(now);
        }

        private void UpdateWatchdog(double now)
        {
            // Перетаскивание — это тоже прогресс: питомца можно держать
            // неподвижно дольше 30 секунд, и сбрасывать его нельзя.
            if (pauseActive || dragging)
            {
                lastProgress = now;
                return;
            }

            if (mode != lastWatchMode ||
                Math.Abs(x - lastWatchX) > 0.5 ||
                Math.Abs(y - lastWatchY) > 0.5)
            {
                lastWatchMode = mode;
                lastWatchX = x;
                lastWatchY = y;
                lastProgress = now;
                return;
            }

            if (now - lastProgress > 30000.0)
            {
                // Ничего не происходит 30 секунд — сбрасываем застрявшее состояние.
                DebugLog("watchdog reset, mode=" + mode);
                lastProgress = now;
                SetStand();
            }
        }

        private void ResolveScreen()
        {
            Screen[] screens = Screen.AllScreens;
            int index = config.Screen;
            if (index < 0 || index >= screens.Length)
                index = 0;

            currentScreen = screens[index];
            screenBounds = currentScreen.Bounds;
            work = AreaOf(currentScreen);

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                dpiScale = g.DpiX / 96.0;
            }
            if (dpiScale <= 0)
                dpiScale = 1.0;
        }

        private void ApplyScale()
        {
            double userScale = config.Scale > 0 ? config.Scale : 1.0;
            scale = dpiScale * userScale;
            width = Math.Max(8, (int)Math.Round(profile.FrameWidth * scale));
            height = Math.Max(8, (int)Math.Round(profile.FrameHeight * scale));
        }

        private void InitSurface()
        {
            screenDc = Native.GetDC(IntPtr.Zero);
            memDc = Native.CreateCompatibleDC(screenDc);

            Native.BITMAPINFOHEADER info = new Native.BITMAPINFOHEADER();
            info.biSize = System.Runtime.InteropServices.Marshal.SizeOf(
                typeof(Native.BITMAPINFOHEADER));
            info.biWidth = width;
            info.biHeight = -height;
            info.biPlanes = 1;
            info.biBitCount = 32;
            info.biCompression = 0;
            info.biSizeImage = width * height * 4;

            IntPtr bits;
            dib = Native.CreateDIBSection(screenDc, ref info, 0, out bits,
                IntPtr.Zero, 0);
            if (dib == IntPtr.Zero)
                throw new InvalidOperationException("Не удалось создать DIB-секцию.");

            oldBitmap = Native.SelectObject(memDc, dib);
            surface = new Bitmap(width, height, width * 4,
                PixelFormat.Format32bppPArgb, bits);
            graphics = Graphics.FromImage(surface);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = SmoothingMode.HighQuality;

            imageAttributes = new ImageAttributes();
            imageAttributes.SetWrapMode(WrapMode.TileFlipXY);

            lastFrame = -1;
            lastFlip = false;
            lastAnimKey = null;
            lastRedraw = true;
            lastUlwX = int.MinValue;
            lastUlwY = int.MinValue;
            lastUlwW = -1;
            lastUlwH = -1;
        }

        private void DestroySurface()
        {
            if (graphics != null)
            {
                graphics.Dispose();
                graphics = null;
            }
            if (surface != null)
            {
                surface.Dispose();
                surface = null;
            }
            if (imageAttributes != null)
            {
                imageAttributes.Dispose();
                imageAttributes = null;
            }
            if (memDc != IntPtr.Zero)
            {
                if (oldBitmap != IntPtr.Zero)
                    Native.SelectObject(memDc, oldBitmap);
                Native.DeleteDC(memDc);
                memDc = IntPtr.Zero;
                oldBitmap = IntPtr.Zero;
            }
            if (dib != IntPtr.Zero)
            {
                Native.DeleteObject(dib);
                dib = IntPtr.Zero;
            }
            if (screenDc != IntPtr.Zero)
            {
                Native.ReleaseDC(IntPtr.Zero, screenDc);
                screenDc = IntPtr.Zero;
            }
        }

        private void ClampToWork()
        {
            double maxX = Math.Max(0, work.Width - width);
            double maxY = Math.Max(0, work.Height - height);
            if (x < 0) x = 0;
            if (y < 0) y = 0;
            if (x > maxX) x = maxX;
            if (y > maxY) y = maxY;
        }

        // После смены рабочей области (панель задач, другой монитор)
        // сохраняем привязку к поверхности: питомец не должен оставаться
        // висеть в воздухе и ждать следующего решения.
        private void RebaseAfterWorkChange(Rectangle oldWork)
        {
            if (attachedWindow != IntPtr.Zero)
            {
                // Питомец стоит на окне: его позиция привязана к окну,
                // а не к рабочей области экрана.
                double dx = oldWork.Left - work.Left;
                double dy = oldWork.Top - work.Top;
                if (mode == "walk" || mode == "climb" || mode == "crawl")
                {
                    moveX0 += dx;
                    moveX1 += dx;
                    moveY0 += dy;
                    moveY1 += dy;
                }
                SyncAttachedPosition();
                return;
            }

            double tol = 6.0 * scale;

            bool wasBottom = y + height >= oldWork.Height - tol;
            bool wasLeft = x <= tol;
            bool wasRight = x + width >= oldWork.Width - tol;
            bool wasTop = !wasBottom && y <= tol;

            if (wasTop)
                y = 0;
            else if (wasBottom)
                y = Math.Max(0, work.Height - height);

            if (wasLeft)
                x = 0;
            else if (wasRight)
                x = Math.Max(0, work.Width - width);

            ClampToWork();

            if (mode == "drag")
                return;

            // Движение рассчитывалось для старой области — начинаем
            // решение заново, чтобы питомец сразу встал на поверхность.
            if (mode == "walk" || mode == "climb" || mode == "crawl")
            {
                mode = "stand";
                SetAnim("stand");
                Decide(Now);
                return;
            }

            double floor = work.Height - height;
            if (y >= floor - 0.5)
                return;

            // Оказались в воздухе (например, убрали панель задач) —
            // падаем сразу, не дожидаясь решения.
            if (mode == "stand" || mode == "sit" || mode == "greet")
                StartFall(Now);
        }

        // ---- Взаимодействие с окнами программ ----

        private void GetSurfaceBounds(out double minX, out double maxX)
        {
            if (attachedWindow != IntPtr.Zero && attachedSurface == "top")
            {
                minX = attachedBounds.Left - work.Left + MinAttachedOffset();
                maxX = Math.Max(minX,
                    attachedBounds.Left - work.Left + MaxAttachedOffset(attachedBounds));
                return;
            }
            minX = 0;
            maxX = Math.Max(0, work.Width - width);
        }

        // Предел ходьбы по окну — не край спрайта, а его середина:
        // питомец может свешиваться с окна наполовину.
        private double MinAttachedOffset()
        {
            return -width / 2.0;
        }

        private double MaxAttachedOffset(Rectangle windowBounds)
        {
            return Math.Max(MinAttachedOffset(),
                windowBounds.Width - width / 2.0);
        }

        private void ClampAttachedOffset(Rectangle windowBounds, ref double offset)
        {
            double min = MinAttachedOffset();
            double max = MaxAttachedOffset(windowBounds);
            if (offset < min) offset = min;
            if (offset > max) offset = max;
        }

        private void RefreshWindowPlatforms()
        {
            Rectangle screen = screenBounds;
            Rectangle area = work;
            uint selfPid;
            Native.GetWindowThreadProcessId(Handle, out selfPid);
            List<WindowPlatform> found = new List<WindowPlatform>();

            Native.EnumWindows(delegate(IntPtr hwnd, IntPtr lparam)
            {
                if (hwnd == IntPtr.Zero || hwnd == Handle || hwnd == gameWindow)
                    return true;
                if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd) ||
                    Native.IsZoomed(hwnd))
                    return true;

                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == selfPid)
                    return true;

                int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
                if ((exStyle & (Native.WS_EX_TOOLWINDOW |
                                Native.WS_EX_NOACTIVATE |
                                Native.WS_EX_TRANSPARENT)) != 0)
                    return true;

                int cloaked;
                if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED,
                        out cloaked, 4) == 0 && cloaked != 0)
                    return true;

                string className = ClassNameOf(hwnd);
                if (IsShellClass(className))
                    return true;

                Rectangle rect;
                if (!GetVisibleWindowRect(hwnd, out rect))
                    return true;
                int minWidth = Math.Max(80, (int)Math.Round(width * 1.5));
                int minHeight = Math.Max(60, (int)Math.Round(height * 0.75));
                if (rect.Width < minWidth || rect.Height < minHeight)
                    return true;
                if (!rect.IntersectsWith(screen))
                    return true;
                if (CoversMonitor(rect, screen))
                    return true;
                // Над окном должно оставаться место для питомца.
                if (rect.Top < area.Top + height + 2)
                    return true;

                // Верхняя кромка должна быть видна, а не перекрыта другим окном.
                Native.POINT point = new Native.POINT();
                point.X = rect.Left + rect.Width / 2;
                point.Y = rect.Top + 3;
                IntPtr hit = Native.WindowFromPoint(point);
                if (hit == IntPtr.Zero ||
                    Native.GetAncestor(hit, Native.GA_ROOT) != hwnd)
                    return true;

                WindowPlatform platform = new WindowPlatform();
                platform.Hwnd = hwnd;
                platform.Bounds = rect;
                found.Add(platform);
                return true;
            }, IntPtr.Zero);

            windowPlatforms.Clear();
            windowPlatforms.AddRange(found);
        }

        private static bool GetVisibleWindowRect(IntPtr hwnd, out Rectangle rect)
        {
            rect = Rectangle.Empty;
            Native.RECT r;
            int result = Native.DwmGetWindowAttribute(hwnd,
                Native.DWMWA_EXTENDED_FRAME_BOUNDS, out r,
                Marshal.SizeOf(typeof(Native.RECT)));
            if (result != 0 || r.Right <= r.Left || r.Bottom <= r.Top)
            {
                if (!Native.GetWindowRect(hwnd, out r))
                    return false;
            }
            if (r.Right <= r.Left || r.Bottom <= r.Top)
                return false;
            rect = new Rectangle(r.Left, r.Top, r.Right - r.Left,
                r.Bottom - r.Top);
            return true;
        }

        private static bool IsWindowUsable(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && Native.IsWindow(hwnd) &&
                   Native.IsWindowVisible(hwnd) && !Native.IsIconic(hwnd);
        }

        private bool FollowAttachedWindow(double now)
        {
            if (attachedWindow == IntPtr.Zero)
                return true;
            if (!config.WindowClimbing)
            {
                DetachWindow(false);
                return false;
            }

            Rectangle rect;
            if (!IsWindowUsable(attachedWindow) ||
                !GetVisibleWindowRect(attachedWindow, out rect))
            {
                DebugLog("attached window gone hwnd=" + attachedWindow);
                DetachWindow(true);
                return false;
            }

            // Развёрнутое на весь экран окно больше не платформа:
            // питомец падает с него, а не висит над экраном.
            if (Native.IsZoomed(attachedWindow) ||
                CoversMonitor(rect, screenBounds))
            {
                DetachWindowOffScreen(now, "window maximized/fullscreen");
                return false;
            }

            bool moved = rect.Left != attachedBounds.Left ||
                         rect.Top != attachedBounds.Top;
            bool resized = rect.Width != attachedBounds.Width ||
                           rect.Height != attachedBounds.Height;
            if (moved || resized)
            {
                if (mode == "walk" || mode == "climb" || mode == "crawl")
                {
                    double dx = rect.Left - attachedBounds.Left;
                    double dy = rect.Top - attachedBounds.Top;
                    moveX0 += dx;
                    moveX1 += dx;
                    moveY0 += dy;
                    moveY1 += dy;
                }
                attachedBounds = rect;
                SyncAttachedPosition();
            }

            // Если питомец вместе с окном выходит за пределы экрана,
            // он падает с окна. При включённом «Переезжать с окном на
            // другой монитор» он переходит на соседний монитор, а падает
            // только когда оказывается за пределами всех мониторов.
            Rectangle petRect = new Rectangle(ScreenX, ScreenY,
                width, height);
            if (!ContainsRect(screenBounds, petRect))
            {
                Screen target = null;
                if (config.FollowWindowMonitors)
                {
                    target = FindScreenContainingCenter(petRect);
                    if (target == null || !IsRectCoveredByScreens(petRect))
                    {
                        DetachWindowOffScreen(now, "pet off-screen");
                        return false;
                    }
                    if (target.Bounds == screenBounds)
                        target = null;
                }
                else
                {
                    DetachWindowOffScreen(now, "pet left screen");
                    return false;
                }

                if (target != null)
                {
                    SwitchScreenForAttachedWindow(target, now);
                    petRect = new Rectangle(ScreenX, ScreenY, width, height);
                    if (!IsRectCoveredByScreens(petRect))
                    {
                        DetachWindowOffScreen(now, "pet off-screen");
                        return false;
                    }
                }
            }

            if (moved || resized)
                lastRedraw = true;
            return true;
        }

        private static bool ContainsRect(Rectangle outer, Rectangle inner)
        {
            return inner.Left >= outer.Left && inner.Top >= outer.Top &&
                   inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;
        }

        private static Screen FindScreenContainingCenter(Rectangle rect)
        {
            Point center = new Point(rect.Left + rect.Width / 2,
                rect.Top + rect.Height / 2);
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].Bounds.Contains(center))
                    return screens[i];
            }
            return null;
        }

        private static bool IsRectCoveredByScreens(Rectangle rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
                return true;

            Screen[] screens = Screen.AllScreens;
            List<int> xs = new List<int>();
            xs.Add(rect.Left);
            xs.Add(rect.Right);
            for (int i = 0; i < screens.Length; i++)
            {
                Rectangle b = screens[i].Bounds;
                if (b.Right <= rect.Left || b.Left >= rect.Right)
                    continue;
                if (b.Left > rect.Left && b.Left < rect.Right)
                    xs.Add(b.Left);
                if (b.Right > rect.Left && b.Right < rect.Right)
                    xs.Add(b.Right);
            }
            xs.Sort();

            for (int k = 0; k + 1 < xs.Count; k++)
            {
                int x0 = xs[k];
                int x1 = xs[k + 1];
                if (x1 <= x0)
                    continue;
                List<Rectangle> bands = new List<Rectangle>();
                for (int i = 0; i < screens.Length; i++)
                {
                    Rectangle b = screens[i].Bounds;
                    if (b.Left <= x0 && b.Right >= x1 &&
                        b.Bottom > rect.Top && b.Top < rect.Bottom)
                        bands.Add(b);
                }
                if (!IsVerticalRangeCovered(bands, rect.Top, rect.Bottom))
                    return false;
            }
            return true;
        }

        private static bool IsVerticalRangeCovered(List<Rectangle> bands,
            int top, int bottom)
        {
            int cursor = top;
            while (cursor < bottom)
            {
                int best = cursor;
                for (int i = 0; i < bands.Count; i++)
                {
                    Rectangle b = bands[i];
                    if (b.Top <= cursor && b.Bottom > best)
                        best = b.Bottom;
                }
                if (best == cursor)
                    return false;
                cursor = best;
            }
            return true;
        }

        private void SwitchScreenForAttachedWindow(Screen screen, double now)
        {
            Screen[] screens = Screen.AllScreens;
            int index = IndexOfScreen(screens, screen.DeviceName);
            Rectangle oldWork = work;
            currentScreen = screen;
            screenBounds = screen.Bounds;
            work = AreaOf(screen);

            double dx = oldWork.Left - work.Left;
            double dy = oldWork.Top - work.Top;
            if (mode == "walk" || mode == "climb" || mode == "crawl")
            {
                moveX0 += dx;
                moveX1 += dx;
                moveY0 += dy;
                moveY1 += dy;
            }
            SyncAttachedPosition();

            bool configChanged = false;
            if (index >= 0 && index != config.Screen)
            {
                config.Screen = index;
                configChanged = true;
            }
            if (configChanged)
                SaveConfigQuietly();
            lastWorkCheck = now;
            lastWindowScan = -100000.0;
            lastRedraw = true;
            DebugLog("follow window screen " + index + " x=" + ScreenX +
                " y=" + ScreenY);
        }

        private void DetachWindowOffScreen(double now, string reason)
        {
            IntPtr hwnd = attachedWindow;
            DebugLog("detach window off-screen: " + reason +
                " hwnd=" + hwnd + " x=" + ScreenX + " y=" + ScreenY);
            DetachWindow(false);
            ignoredLandingWindow = hwnd;
            ignoredLandingUntil = now + 1500.0;

            // Не даём питомцу упасть за пределами экрана: возвращаем его
            // в видимую область текущего монитора.
            double maxLocalX = Math.Max(0, screenBounds.Width - width);
            double maxLocalY = Math.Max(0, screenBounds.Height - height);
            double localX = ScreenX - screenBounds.Left;
            double localY = ScreenY - screenBounds.Top;
            if (localX < 0) localX = 0;
            else if (localX > maxLocalX) localX = maxLocalX;
            if (localY < 0) localY = 0;
            else if (localY > maxLocalY) localY = maxLocalY;
            x = localX + screenBounds.Left - work.Left;
            y = localY + screenBounds.Top - work.Top;

            pendingGreet = false;
            StartFall(now);
        }

        private void SyncAttachedPosition()
        {
            if (attachedWindow == IntPtr.Zero)
                return;
            Rectangle r = attachedBounds;
            if (attachedSurface == "top")
            {
                ClampAttachedOffset(r, ref attachedOffsetX);
                x = r.Left - work.Left + attachedOffsetX;
                y = r.Top - work.Top - height;
            }
            else if (attachedSurface == "left")
            {
                double maxOffset = Math.Max(0, r.Height - height);
                if (attachedOffsetY < 0) attachedOffsetY = 0;
                if (attachedOffsetY > maxOffset) attachedOffsetY = maxOffset;
                x = r.Left - work.Left - width;
                y = r.Top - work.Top + attachedOffsetY;
            }
            else if (attachedSurface == "right")
            {
                double maxOffset = Math.Max(0, r.Height - height);
                if (attachedOffsetY < 0) attachedOffsetY = 0;
                if (attachedOffsetY > maxOffset) attachedOffsetY = maxOffset;
                x = r.Right - work.Left;
                y = r.Top - work.Top + attachedOffsetY;
            }
        }

        private void DetachWindow(bool fall)
        {
            if (attachedWindow == IntPtr.Zero)
            {
                climbingWindow = IntPtr.Zero;
                climbingStage = 0;
                return;
            }

            DebugLog("detach window fall=" + fall);
            attachedWindow = IntPtr.Zero;
            attachedSurface = "";
            climbingWindow = IntPtr.Zero;
            climbingStage = 0;
            if (fall)
            {
                pendingGreet = false;
                mode = "fall";
                SetAnim("fall");
                flyVx = 0;
                flyVy = 0;
                bounced = false;
            }
            lastRedraw = true;
        }

        public void ApplyWindowClimbingChange()
        {
            if (!config.WindowClimbing)
            {
                windowPlatforms.Clear();
                attachedWindow = IntPtr.Zero;
                attachedSurface = "";
                climbingWindow = IntPtr.Zero;
                climbingStage = 0;
                ignoredLandingWindow = IntPtr.Zero;
                ignoredLandingUntil = -100000.0;
                lastOcclusionCheck = -100000.0;
                lastWindowScan = -100000.0;
                lastWindowClimb = -100000.0;
                if (!dragging && !traveling && mode != "fall" && mode != "land")
                {
                    double floor = work.Height - height;
                    if (y < floor - 0.5)
                        StartFall(Now);
                    else
                        SetStand();
                }
                lastRedraw = true;
            }
            else
            {
                lastWindowScan = -100000.0;
            }
            Present(Now);
        }

        private void DecideOnWindow(double now)
        {
            if (attachedWindow == IntPtr.Zero || attachedSurface != "top")
            {
                Decide(now);
                return;
            }

            double tol = 5.0 * scale;
            double minX = attachedBounds.Left - work.Left + MinAttachedOffset();
            double maxX = Math.Max(minX,
                attachedBounds.Left - work.Left + MaxAttachedOffset(attachedBounds));
            bool atLeft = x <= minX + tol;
            bool atRight = x >= maxX - tol;

            if (atLeft && atRight)
            {
                DetachWindow(false);
                StartFall(now);
                return;
            }

            if (atLeft)
                direction = 1;
            else if (atRight)
                direction = -1;
            else if (random.NextDouble() < TurnChance)
                direction = -direction;

            // С окна тоже можно перебраться на соседнее окно, если
            // до его боковины действительно можно дотянуться.
            if (now - lastWindowClimb >= 8000.0 &&
                random.NextDouble() < 0.22 &&
                TryStartWindowClimb(now))
                return;

            double roll = random.NextDouble();
            if (roll < 0.10)
            {
                Sit(now);
                return;
            }
            if (roll < 0.20 && (atLeft || atRight))
            {
                // С края окна иногда спрыгиваем вниз: сдвигаемся за край,
                // иначе падение тут же приземлится обратно на это же окно.
                double localLeft = attachedBounds.Left - work.Left;
                double localRight = attachedBounds.Right - work.Left;
                double jumpX = atLeft ? localLeft - width : localRight;
                double maxLocalX = Math.Max(0, work.Width - width);
                if (jumpX < 0) jumpX = 0;
                if (jumpX > maxLocalX) jumpX = maxLocalX;
                double overlap = Math.Min(jumpX + width, localRight) -
                                 Math.Max(jumpX, localLeft);
                if (overlap <= 0.5)
                {
                    x = jumpX;
                    DetachWindow(false);
                    StartFall(now);
                    return;
                }
            }
            Walk(now);
        }

        private bool TryStartWindowClimb(double now)
        {
            if (!config.WindowClimbing || traveling ||
                windowPlatforms.Count == 0)
                return false;

            bool onFloor = attachedWindow == IntPtr.Zero &&
                y + height >= work.Height - 6.0 * scale;
            bool onWindow = attachedWindow != IntPtr.Zero &&
                attachedSurface == "top";
            if (!onFloor && !onWindow)
                return false;

            double petAbsX = ScreenX;
            double petTop = ScreenY;
            double reachX = Math.Max(width * 1.5, 120.0 * scale);
            double minSurfaceX;
            double maxSurfaceX;
            if (onWindow)
                GetSurfaceBounds(out minSurfaceX, out maxSurfaceX);
            else
            {
                minSurfaceX = 0;
                maxSurfaceX = Math.Max(0, work.Width - width);
            }

            WindowPlatform best = null;
            double bestScore = double.MaxValue;

            for (int i = 0; i < windowPlatforms.Count; i++)
            {
                WindowPlatform win = windowPlatforms[i];
                if (win.Hwnd == attachedWindow)
                    continue;
                if (!IsWindowUsable(win.Hwnd) || Native.IsZoomed(win.Hwnd))
                    continue;
                Rectangle r = win.Bounds;
                if (r.Top >= petTop - 10.0 * scale)
                    continue;
                // Боковина окна должна дотягиваться до питомца: окно,
                // висящее целиком выше его головы, недосягаемо.
                if (r.Bottom < petTop - 2.0 * scale)
                    continue;
                if (r.Top < work.Top + height + 2)
                    continue;

                double leftBase = r.Left - width;
                double rightBase = r.Right;
                double baseAbs = Math.Abs(petAbsX - leftBase) <=
                                 Math.Abs(petAbsX - rightBase)
                    ? leftBase : rightBase;
                double localBase = baseAbs - work.Left;
                if (localBase < -4 || localBase > work.Width - width + 4)
                    continue;

                // С другого окна достаём только до соседней боковины.
                if (onWindow &&
                    (localBase < minSurfaceX - reachX ||
                     localBase > maxSurfaceX + reachX))
                    continue;

                double dist = Math.Abs(localBase - x);
                if (onFloor && dist > 800.0 * scale)
                    continue;
                double score = dist + Math.Abs(r.Top - petTop) * 0.35;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = win;
                }
            }

            if (best == null)
                return false;

            lastWindowClimb = now;
            BeginWindowClimb(best, now);
            return true;
        }

        private void BeginWindowClimb(WindowPlatform win, double now)
        {
            if (attachedWindow != IntPtr.Zero)
                DetachWindow(false);

            Rectangle r = win.Bounds;
            double leftBase = r.Left - work.Left - width;
            double rightBase = r.Right - work.Left;
            bool fromLeft = Math.Abs(x - leftBase) <= Math.Abs(x - rightBase);
            double sideX = fromLeft ? leftBase : rightBase;
            sideX = Math.Max(0, Math.Min(work.Width - width, sideX));

            climbingWindow = win.Hwnd;
            climbingStage = 0;
            climbingFromLeft = fromLeft;
            DebugLog("window climb start hwnd=" + win.Hwnd + " side=" +
                (fromLeft ? "left" : "right") + " x=" + Math.Round(x) +
                " y=" + Math.Round(y));

            if (Math.Abs(x - sideX) > 1.0)
            {
                direction = sideX >= x ? 1 : -1;
                BeginMove("walk", "walk", sideX, y, now);
                if (climbingWindow == IntPtr.Zero)
                    return;
                if (mode == "walk")
                    return;
            }
            else
            {
                x = sideX;
            }
            StartWindowSideClimb(now);
        }

        private void StartWindowSideClimb(double now)
        {
            if (climbingWindow == IntPtr.Zero)
                return;
            Rectangle r;
            if (!GetVisibleWindowRect(climbingWindow, out r))
            {
                climbingWindow = IntPtr.Zero;
                climbingStage = 0;
                SetStand();
                return;
            }
            climbingStage = 1;
            double sideX = climbingFromLeft
                ? r.Left - work.Left - width
                : r.Right - work.Left;
            // Забираемся на верхнюю кромку, когда над ней уже показалась
            // заметная часть спрайта (30 % высоты), а не когда питомец
            // полностью вылез над окном и висит в воздухе.
            double targetY = r.Top - work.Top - height * 0.3;
            x = sideX;
            // При подъёме по боковой стороне окна спрайт должен быть
            // повёрнут лицом к окну: слева — вправо, справа — влево.
            direction = climbingFromLeft ? 1 : -1;
            DebugLog("window side climb hwnd=" + climbingWindow + " y=" +
                Math.Round(y) + "->" + Math.Round(targetY) + " dir=" +
                direction);
            if (targetY >= y - 0.5)
            {
                MountWindowTop(now);
                return;
            }
            BeginMove("climb", "climb", sideX, targetY, now);
            if (climbingWindow != IntPtr.Zero && mode != "climb")
                MountWindowTop(now);
        }

        private void MountWindowTop(double now)
        {
            IntPtr hwnd = climbingWindow;
            climbingWindow = IntPtr.Zero;
            climbingStage = 0;
            Rectangle r;
            if (hwnd == IntPtr.Zero || !IsWindowUsable(hwnd) ||
                !GetVisibleWindowRect(hwnd, out r))
            {
                SetStand();
                StartFall(now);
                return;
            }

            double local = x - (r.Left - work.Left);
            ClampAttachedOffset(r, ref local);

            attachedWindow = hwnd;
            attachedSurface = "top";
            attachedBounds = r;
            attachedOffsetX = local;
            attachedOffsetY = 0;
            SyncAttachedPosition();
            direction = climbingFromLeft ? 1 : -1;
            mode = "stand";
            SetAnim("stand");
            nextDecision = now + 900.0 + random.Next(0, 900);
            lastRedraw = true;
            DebugLog("mounted window top x=" + Math.Round(x) + " y=" +
                Math.Round(y) + " hwnd=" + hwnd);
            Present(now);
        }

        private bool TryLandOnWindow(double prevBottom, double newBottom,
            double now)
        {
            if (!config.WindowClimbing || windowPlatforms.Count == 0)
                return false;

            for (int i = 0; i < windowPlatforms.Count; i++)
            {
                WindowPlatform win = windowPlatforms[i];
                if (!IsWindowUsable(win.Hwnd) || Native.IsZoomed(win.Hwnd))
                    continue;
                if (win.Hwnd == ignoredLandingWindow &&
                    now < ignoredLandingUntil)
                    continue;
                Rectangle r = win.Bounds;
                if (prevBottom > r.Top + 1 || newBottom < r.Top)
                    continue;
                int overlap = Math.Min(ScreenX + width, r.Right) -
                              Math.Max(ScreenX, r.Left);
                if (overlap < Math.Min(width, r.Width) * 0.5)
                    continue;

                double local = x - (r.Left - work.Left);
                ClampAttachedOffset(r, ref local);

                attachedWindow = win.Hwnd;
                attachedSurface = "top";
                attachedBounds = r;
                attachedOffsetX = local;
                attachedOffsetY = 0;
                SyncAttachedPosition();
                flyVx = 0;
                flyVy = 0;
                bounced = false;
                DebugLog("land on window hwnd=" + win.Hwnd + " x=" +
                    Math.Round(x) + " y=" + Math.Round(y));
                Land(now);
                return true;
            }
            return false;
        }

        private bool TryAttachAtDrop(double now)
        {
            if (!config.WindowClimbing || windowPlatforms.Count == 0)
                return false;

            double bottom = ScreenY + height;
            double tol = 28.0 * scale;
            WindowPlatform best = null;
            double bestDelta = double.MaxValue;

            for (int i = 0; i < windowPlatforms.Count; i++)
            {
                WindowPlatform win = windowPlatforms[i];
                if (!IsWindowUsable(win.Hwnd) || Native.IsZoomed(win.Hwnd))
                    continue;
                Rectangle r = win.Bounds;
                int overlap = Math.Min(ScreenX + width, r.Right) -
                              Math.Max(ScreenX, r.Left);
                if (overlap < Math.Min(width, r.Width) * 0.5)
                    continue;
                double delta = Math.Abs(bottom - r.Top);
                if (delta > tol)
                    continue;
                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    best = win;
                }
            }
            if (best == null)
                return false;

            Rectangle br = best.Bounds;
            Rectangle current;
            if (IsWindowUsable(best.Hwnd) &&
                GetVisibleWindowRect(best.Hwnd, out current))
                br = current;
            double local = x - (br.Left - work.Left);
            ClampAttachedOffset(br, ref local);

            attachedWindow = best.Hwnd;
            attachedSurface = "top";
            attachedBounds = br;
            attachedOffsetX = local;
            attachedOffsetY = 0;
            SyncAttachedPosition();
            pendingGreet = false;
            mode = "stand";
            SetAnim("stand");
            nextDecision = now + 1200.0 + random.Next(0, 800);
            DebugLog("attach at drop hwnd=" + best.Hwnd + " x=" +
                Math.Round(x) + " y=" + Math.Round(y));
            lastRedraw = true;
            return true;
        }

        private void CheckAttachedWindowOcclusion(double now)
        {
            if (attachedWindow == IntPtr.Zero)
                return;

            Rectangle pet = new Rectangle(ScreenX, ScreenY, width, height);
            IntPtr hwnd = Native.GetTopWindow(IntPtr.Zero);
            int guard = 0;
            while (hwnd != IntPtr.Zero && guard++ < 4096)
            {
                if (hwnd == attachedWindow)
                    return;
                if (IsOcclusionCandidate(hwnd))
                {
                    Rectangle r;
                    if (GetVisibleWindowRect(hwnd, out r) &&
                        TryHandleOcclusion(hwnd, r, pet, now))
                        return;
                }
                hwnd = Native.GetWindow(hwnd, Native.GW_HWNDNEXT);
            }
        }

        private bool IsOcclusionCandidate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == Handle || hwnd == gameWindow)
                return false;
            if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd))
                return false;

            uint selfPid;
            Native.GetWindowThreadProcessId(Handle, out selfPid);
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == selfPid)
                return false;

            int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            if ((exStyle & (Native.WS_EX_TOOLWINDOW |
                            Native.WS_EX_NOACTIVATE |
                            Native.WS_EX_TRANSPARENT)) != 0)
                return false;

            int cloaked;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED,
                    out cloaked, 4) == 0 && cloaked != 0)
                return false;

            return !IsShellClass(ClassNameOf(hwnd));
        }

        private bool TryHandleOcclusion(IntPtr hwnd, Rectangle w,
            Rectangle pet, double now)
        {
            int overlapX = Math.Min(pet.Right, w.Right) -
                           Math.Max(pet.Left, w.Left);
            if (overlapX <= 0)
                return false;

            bool vertical = w.Top < pet.Bottom && w.Bottom > pet.Top;
            double stepReach = Math.Max(24.0 * scale, height * 0.35);
            bool belowNear = !vertical &&
                w.Top >= pet.Bottom - 2.0 * scale &&
                w.Top <= pet.Bottom + stepReach;
            if (belowNear)
            {
                if (overlapX >= Math.Min(width, w.Width) * 0.5 &&
                    StepOntoWindow(hwnd, w, now))
                    return true;
                return false;
            }
            if (!vertical)
                return false;

            double tol = 2.0 * scale;
            bool leftEdgeInside = w.Left > pet.Left + tol &&
                                  w.Left < pet.Right - tol;
            bool rightEdgeInside = w.Right > pet.Left + tol &&
                                   w.Right < pet.Right - tol;
            if (leftEdgeInside || rightEdgeInside)
            {
                bool shiftRight;
                if (leftEdgeInside && !rightEdgeInside)
                    shiftRight = false; // окно наезжает справа — уходим влево
                else if (rightEdgeInside && !leftEdgeInside)
                    shiftRight = true; // окно наезжает слева — уходим вправо
                else
                {
                    double minX;
                    double maxX;
                    GetSurfaceBounds(out minX, out maxX);
                    double rightTarget = w.Right - work.Left + 1.0;
                    double leftTarget = w.Left - work.Left - width - 1.0;
                    bool canRight = rightTarget <= maxX + 0.5;
                    bool canLeft = leftTarget >= minX - 0.5;
                    if (!canRight && !canLeft)
                    {
                        OcclusionDrop(hwnd, now);
                        return true;
                    }
                    shiftRight = canRight &&
                        (!canLeft || (maxX - x) >= (x - minX));
                }
                ShiftFromOccluder(hwnd, w, shiftRight, now);
                return true;
            }

            // Окно накрыло питомца по всей ширине: сверху — падаем,
            // снизу — переступаем на его верхнюю кромку.
            if (w.Top <= pet.Top + height * 0.5)
            {
                OcclusionDrop(hwnd, now);
                return true;
            }
            return StepOntoWindow(hwnd, w, now);
        }

        private void ShiftFromOccluder(IntPtr hwnd, Rectangle w,
            bool shiftRight, double now)
        {
            double minX;
            double maxX;
            GetSurfaceBounds(out minX, out maxX);
            double targetX = shiftRight
                ? w.Right - work.Left + 1.0
                : w.Left - work.Left - width - 1.0;
            if (targetX < minX) targetX = minX;
            if (targetX > maxX) targetX = maxX;
            x = targetX;
            attachedOffsetX = x - (attachedBounds.Left - work.Left);
            direction = shiftRight ? 1 : -1;
            if (mode == "walk" || mode == "crawl" || mode == "climb")
            {
                mode = "stand";
                SetAnim("stand");
                nextDecision = now + 800.0 + random.Next(0, 700);
            }
            lastRedraw = true;
            DebugLog("window occlusion shift " +
                (shiftRight ? "right" : "left") + " x=" + Math.Round(x) +
                " by=" + hwnd);

            Rectangle pet = new Rectangle(ScreenX, ScreenY, width, height);
            int overlapX = Math.Min(pet.Right, w.Right) -
                           Math.Max(pet.Left, w.Left);
            bool vertical = w.Top < pet.Bottom && w.Bottom > pet.Top;
            if (vertical && overlapX > 1)
                OcclusionDrop(hwnd, now);
        }

        private bool StepOntoWindow(IntPtr hwnd, Rectangle r, double now)
        {
            if (!IsWindowUsable(hwnd) || Native.IsZoomed(hwnd))
                return false;
            if (r.Top < work.Top + height + 2)
                return false;

            double local = x - (r.Left - work.Left);
            ClampAttachedOffset(r, ref local);
            IntPtr old = attachedWindow;
            attachedWindow = hwnd;
            attachedSurface = "top";
            attachedBounds = r;
            attachedOffsetX = local;
            attachedOffsetY = 0;
            SyncAttachedPosition();
            pendingGreet = false;
            mode = "stand";
            SetAnim("stand");
            nextDecision = now + 1000.0 + random.Next(0, 800);
            lastRedraw = true;
            DebugLog("window occlusion step onto hwnd=" + hwnd +
                " old=" + old + " x=" + Math.Round(x) + " y=" +
                Math.Round(y));
            return true;
        }

        private void OcclusionDrop(IntPtr occluder, double now)
        {
            IntPtr hwnd = attachedWindow;
            DebugLog("window occluded from above hwnd=" + hwnd +
                " by=" + occluder);
            DetachWindow(false);
            ignoredLandingWindow = hwnd;
            ignoredLandingUntil = now + 1500.0;
            pendingGreet = false;
            StartFall(now);
            lastRedraw = true;
        }

        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                double now = Now;
                UpdateGameMode(now);
                UpdateWatchdog(now);

                // Если кнопка мыши отпущена, а окно всё ещё считает себя
                // перетаскиваемым (потеряли WM_LBUTTONUP), завершаем drag:
                // иначе питомец навсегда замирает на месте.
                if (dragging && (Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) == 0)
                {
                    DebugLog("drag watchdog: button released");
                    EndDrag();
                }

                if (pauseActive)
                {
                    // Пауза должна замораживать не только движение, но и
                    // анимацию: иначе питомец «шагает» на месте под меню,
                    // а после выхода из полноэкранной игры прыгает по кадрам.
                    Present(pauseStart);
                    return;
                }

                double dt = 0;
                if (lastTickMs >= 0)
                    dt = (now - lastTickMs) / 1000.0;
                lastTickMs = now;
                if (dt < 0) dt = 0;
                if (dt > 0.1) dt = 0.1;

                if (!dragging && config.WindowClimbing &&
                    now - lastWindowScan >= 500.0)
                {
                    lastWindowScan = now;
                    RefreshWindowPlatforms();
                }

                if (!dragging)
                {
                    if (Frozen)
                    {
                        Present(now);
                        return;
                    }
                    if (attachedWindow != IntPtr.Zero && !traveling)
                        FollowAttachedWindow(now);
                    if (attachedWindow != IntPtr.Zero && !traveling &&
                        now - lastOcclusionCheck >= 100.0)
                    {
                        lastOcclusionCheck = now;
                        CheckAttachedWindowOcclusion(now);
                    }
                    if (traveling)
                        UpdateTravel(now);
                    else if (mode == "walk" || mode == "climb" || mode == "crawl")
                        UpdateLinearMove(now);
                    else if (mode == "fall")
                        UpdateFall(now, dt);
                    else if (mode == "land")
                    {
                        AnimClip fallClip = profile.Get("fall");
                        double landDuration = fallClip != null
                            ? fallClip.LandingDurationMs(LandingFrameMs)
                            : 0.0;
                        if (now - animStart >= landDuration)
                            SetStand();
                    }
                    else if (mode == "sit" || mode == "greet")
                    {
                        if (now >= stateUntil)
                            SetStand();
                    }
                    else if (mode == "stand")
                    {
                        if (now >= nextDecision)
                        {
                            if (attachedWindow != IntPtr.Zero &&
                                attachedSurface == "top")
                                DecideOnWindow(now);
                            else
                                Decide(now);
                        }
                    }
                }

                CheckWorkArea(now);
                Present(now);
            }
            catch
            {
                // Питомец не должен убивать приложение из-за случайной ошибки.
            }
        }

        private void UpdateLinearMove(double now)
        {
            string finishedMode = mode;
            double duration = moveEnd - moveStart;
            double t = duration <= 0 ? 1.0 : (now - moveStart) / duration;
            if (t >= 1.0)
            {
                x = moveX1;
                y = moveY1;
                if (climbingWindow != IntPtr.Zero && climbingStage == 0)
                {
                    StartWindowSideClimb(now);
                    return;
                }
                if (climbingWindow != IntPtr.Zero && climbingStage == 1)
                {
                    MountWindowTop(now);
                    return;
                }
                UpdateAttachedOffset();
                if (finishedMode == "climb")
                    SetIdle("climb");
                else if (finishedMode == "crawl")
                    SetIdle("crawl");
                else
                    SetStand();
                return;
            }
            if (t < 0) t = 0;
            x = moveX0 + (moveX1 - moveX0) * t;
            y = moveY0 + (moveY1 - moveY0) * t;
            UpdateAttachedOffset();
        }

        private void UpdateAttachedOffset()
        {
            if (attachedWindow == IntPtr.Zero || attachedSurface != "top")
                return;
            attachedOffsetX = x - (attachedBounds.Left - work.Left);
        }

        private void UpdateFall(double now, double dt)
        {
            double gravity = 2600.0 * scale;
            double maxFall = 2600.0 * scale;

            flyVy += gravity * dt;
            if (flyVy > maxFall) flyVy = maxFall;

            // Вверх по инерции — кадр прыжка, вниз — кадр падения.
            if (flyVy < 0)
            {
                if (anim != "jump")
                {
                    DebugLog("air: jump");
                    SetAnim("jump");
                }
            }
            else if (anim != "fall")
            {
                DebugLog("air: fall");
                SetAnim("fall");
            }

            double prevBottom = ScreenY + height;
            x += flyVx * dt;
            y += flyVy * dt;

            if (flyVy > 0 && TryLandOnWindow(prevBottom, ScreenY + height, now))
                return;

            double maxX = Math.Max(0, work.Width - width);
            if (x < 0)
            {
                if (random.NextDouble() < WallGrabChance)
                {
                    GrabWall(-1, now);
                    return;
                }
                x = 0;
                if (flyVx < 0) flyVx = -flyVx * 0.5;
                direction = 1;
                DebugLog("bounce wall -1");
            }
            else if (x > maxX)
            {
                if (random.NextDouble() < WallGrabChance)
                {
                    GrabWall(1, now);
                    return;
                }
                x = maxX;
                if (flyVx > 0) flyVx = -flyVx * 0.5;
                direction = -1;
                DebugLog("bounce wall 1");
            }
            if (y < 0)
            {
                if (random.NextDouble() < CeilingGrabChance)
                {
                    GrabCeiling(now);
                    return;
                }
                y = 0;
                if (flyVy < 0) flyVy = -flyVy * 0.4;
                DebugLog("bounce ceiling");
            }

            double floor = work.Height - height;
            if (y >= floor)
            {
                y = floor;
                if (!bounced && flyVy > 1100.0 * scale)
                {
                    flyVy = -flyVy * 0.28;
                    bounced = true;
                }
                else
                {
                    flyVx = 0;
                    flyVy = 0;
                    Land(now);
                }
            }
        }

        private void Decide(double now)
        {
            double tolerance = 5.0 * scale;
            bool touchBottom = y + height >= work.Height - tolerance;
            bool touchTop = y <= tolerance;
            bool touchLeft = x <= tolerance;
            bool touchRight = x + width >= work.Width - tolerance;

            // Иногда разворачиваемся на полу или потолке.
            bool wantTurn = random.NextDouble() < TurnChance;

            if (touchTop && touchLeft)
            {
                direction = 1;
                Crawl(now);
                return;
            }
            if (touchTop && touchRight)
            {
                direction = -1;
                Crawl(now);
                return;
            }
            if (touchTop)
            {
                double distance = RandomBetween(60, 90) * scale;
                if (wantTurn)
                    direction = -direction;
                double nextX = x + direction * distance;
                if (nextX < 0 || nextX > work.Width - width)
                {
                    if (random.NextDouble() < DropProbability)
                    {
                        StartFall(now);
                        return;
                    }
                    direction = -direction;
                }
                Crawl(now);
                return;
            }
            if (touchLeft)
            {
                direction = -1;
                Climb(now);
                return;
            }
            if (touchRight)
            {
                direction = 1;
                Climb(now);
                return;
            }
            if (touchBottom)
            {
                if (config.WindowClimbing && attachedWindow == IntPtr.Zero &&
                    now - lastWindowClimb >= 8000.0 &&
                    random.NextDouble() < 0.22 &&
                    TryStartWindowClimb(now))
                    return;
                if (random.NextDouble() < 0.10)
                {
                    Sit(now);
                    return;
                }
                if (wantTurn)
                    direction = -direction;
                Walk(now);
                return;
            }

            StartFall(now);
        }

        private void Walk(double now)
        {
            double distance = RandomBetween(200, 300) * scale;
            double targetX = x + direction * distance;
            double minX;
            double maxX;
            GetSurfaceBounds(out minX, out maxX);

            if (targetX < minX || targetX > maxX)
            {
                // Как в DPet: чаще разворачиваемся, чем доходим до стены.
                if (random.NextDouble() < 0.7)
                {
                    direction = -direction;
                    targetX = x + direction * distance;
                }
                if (targetX < minX) targetX = minX;
                if (targetX > maxX) targetX = maxX;
            }

            if (Math.Abs(targetX - x) < 1)
            {
                SetStand();
                return;
            }
            DebugLog("walk dir=" + direction + " " + Math.Round(x) + "->" +
                Math.Round(targetX));
            BeginMove("walk", "walk", targetX, y, now);
        }

        private void Climb(double now)
        {
            double distance = RandomBetween(60, 90) * scale;
            double targetY = y - distance;
            if (targetY < 0) targetY = 0;
            if (y - targetY < 1)
            {
                Crawl(now);
                return;
            }
            DebugLog("climb " + Math.Round(y) + "->" + Math.Round(targetY));
            BeginMove("climb", "climb", x, targetY, now);
        }

        private void Crawl(double now)
        {
            double distance = RandomBetween(60, 90) * scale;
            double targetX = x + direction * distance;
            double minX;
            double maxX;
            GetSurfaceBounds(out minX, out maxX);

            if (targetX < minX) targetX = minX;
            if (targetX > maxX) targetX = maxX;

            if (Math.Abs(targetX - x) < 1)
            {
                direction = x <= scale * 5 ? 1 : -1;
                targetX = x + direction * distance;
                if (targetX < minX) targetX = minX;
                if (targetX > maxX) targetX = maxX;
            }

            DebugLog("crawl dir=" + direction + " " + Math.Round(x) + "->" +
                Math.Round(targetX));
            BeginMove("crawl", "crawl", targetX, y, now);
        }
        private void BeginMove(string newMode, string newAnim, double targetX,
            double targetY, double now)
        {
            mode = newMode;
            SetAnim(newAnim);

            moveX0 = x;
            moveY0 = y;
            moveX1 = targetX;
            moveY1 = targetY;
            moveStart = now;

            double dx = targetX - x;
            double dy = targetY - y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double speed = SpeedPxPerMs;
            if (distance < 0.5 || speed <= 0)
            {
                x = targetX;
                y = targetY;
                UpdateAttachedOffset();
                SetStand();
                return;
            }
            moveEnd = now + distance / speed;
        }

        private void Sit(double now)
        {
            AnimClip clip = profile.Get("sit");
            double animMs = clip != null
                ? (clip.FrameMs != null && clip.FrameMs.Length == clip.Count
                    ? Math.Max(100.0, clip.DurationMs)
                    : Math.Max(100.0, clip.Count * 100.0))
                : 100.0;

            DebugLog("sit: " + Math.Round(animMs) + " ms animation + 5 s hold");
            mode = "sit";
            SetAnim("sit");
            stateUntil = now + animMs + 5000.0;
            nextDecision = stateUntil;
        }

        private void StartFall(double now)
        {
            DetachWindow(false);
            double floor = work.Height - height;
            if (y >= floor - 0.5)
            {
                SetStand();
                return;
            }
            DebugLog("fall from y=" + Math.Round(y) + " x=" + Math.Round(x));
            mode = "fall";
            SetAnim("fall");
            flyVx = 0;
            flyVy = 0;
            bounced = false;
        }

        private void Land(double now)
        {
            DebugLog("land x=" + Math.Round(x) + " y=" + Math.Round(y));

            AnimClip fallClip = profile.Get("fall");
            if (fallClip != null && fallClip.Count > 1)
            {
                // Первый кадр — полёт, остальные проигрываются при приземлении.
                DebugLog("landing frames: " + (fallClip.Count - 1));
                mode = "land";
                SetAnim("fall");
                return;
            }
            SetStand();
        }

        private void SetStand()
        {
            double floorTolerance = 5.0 * scale;
            if (pendingGreet &&
                y + height >= work.Height - floorTolerance)
            {
                pendingGreet = false;
                DebugLog("pending greet after landing");
                Greet();
                return;
            }
            mode = "stand";
            bool animate = random.NextDouble() < IdleAnimChance;
            DebugLog("stand: " + (animate ? "animation" : "still"));
            if (animate)
                SetAnim("stand");
            else
                SetPose("stand", 0);
            nextDecision = Now + 2000.0 + random.Next(0, 1000);
        }

        private void SetIdle(string poseAnim)
        {
            // Стоим на месте неподвижно, замирая на том кадре, где остановились.
            int frame = CurrentAnimationFrame();
            mode = "stand";
            DebugLog("idle pose: " + poseAnim + " frame " + frame);
            SetPose(poseAnim, frame);
            nextDecision = Now + 2000.0 + random.Next(0, 1000);
        }

        private int CurrentAnimationFrame()
        {
            AnimClip clip = profile.Get(anim);
            if (clip == null || clip.Count < 1)
                return 0;

            int count = clip.Count;
            double t = Now - animStart;
            if (t < 0) t = 0;
            if (clip.FrameMs != null && clip.FrameMs.Length == count)
                return clip.FrameAt(t, true);

            double duration = clip.DurationMs > 1 ? clip.DurationMs : 1000.0;
            double pos = t * count / duration;
            return ((int)Math.Floor(pos)) % count;
        }

        private void SetAnim(string name)
        {
            anim = name;
            animStart = Now;
            staticPose = false;
            lastFrame = -1;
            lastAnimKey = null;
        }

        private void SetPose(string name, int frame)
        {
            anim = name;
            animStart = Now;
            staticPose = true;
            staticFrame = frame;
            lastFrame = -1;
            lastAnimKey = null;
        }

        private double RandomBetween(int min, int max)
        {
            if (max <= min)
                return min;
            return min + random.NextDouble() * (max - min);
        }

        private void CheckWorkArea(double now)
        {
            // Пока идёт переход между мониторами, экран и рабочую область
            // меняет сам маршрут, а не слежение за окном.
            if (traveling)
                return;

            if (now - lastWorkCheck < 2000.0)
                return;
            lastWorkCheck = now;

            Screen[] screens = Screen.AllScreens;
            Screen screen = null;

            if (config.DragMonitors)
            {
                // Мониторы могут переставляться (например, после полноэкранной
                // игры), поэтому ориентируемся на тот экран, где реально окно.
                Point center = new Point(ScreenX + width / 2,
                    ScreenY + height / 2);
                screen = Screen.FromPoint(center);
            }
            else
            {
                // «Переход между мониторами» выключен: экран меняем только
                // если текущий монитор пропал (отключили/переставили).
                screen = FindScreen(screens, currentScreen.DeviceName);
                if (screen == null)
                {
                    Point center = new Point(ScreenX + width / 2,
                        ScreenY + height / 2);
                    screen = Screen.FromPoint(center);
                }
            }

            if (screen == null)
                return;

            int index = IndexOfScreen(screens, screen.DeviceName);

            Rectangle area = AreaOf(screen);
            if (screen.Bounds == screenBounds && area == work &&
                index == config.Screen)
                return;

            currentScreen = screen;
            screenBounds = screen.Bounds;
            Rectangle oldWork = work;
            work = area;

            if (index >= 0 && index != config.Screen)
            {
                config.Screen = index;
                DebugLog("screen follow " + index);
                try
                {
                    config.Save();
                }
                catch
                {
                }
            }

            RebaseAfterWorkChange(oldWork);
            lastRedraw = true;
        }

        private static Screen FindScreen(Screen[] screens, string deviceName)
        {
            for (int i = 0; i < screens.Length; i++)
            {
                if (string.Equals(screens[i].DeviceName, deviceName,
                        StringComparison.OrdinalIgnoreCase))
                    return screens[i];
            }
            return null;
        }

        private static int IndexOfScreen(Screen[] screens, string deviceName)
        {
            for (int i = 0; i < screens.Length; i++)
            {
                if (string.Equals(screens[i].DeviceName, deviceName,
                        StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private void ApplyZOrder()
        {
            if (Handle == IntPtr.Zero)
                return;

            int flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE |
                        Native.SWP_NOACTIVATE;

            if (gameWindow != IntPtr.Zero)
            {
                Native.SetWindowPos(Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0,
                    flags);
                Native.SetWindowPosByHandle(Handle, gameWindow, 0, 0, 0, 0,
                    flags);
                return;
            }

            if (config.AlwaysOnTop)
            {
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    flags);
            }
            else
            {
                Native.SetWindowPos(Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0,
                    flags);
                Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0,
                    flags);
            }
        }

        private void UpdateGameMode(double now)
        {
            if (now - lastGameCheck < 700.0)
                return;
            lastGameCheck = now;

            if (!config.GameMode || !config.AlwaysOnTop)
            {
                bool hadGame = gameWindow != IntPtr.Zero || gameFullscreen ||
                               gameHidden;
                gameWindow = IntPtr.Zero;
                gameFullscreen = false;

                if (gameHidden)
                {
                    gameHidden = false;
                    Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                    lastRedraw = true;
                }
                if (hadGame)
                    ApplyZOrder();

                SetGamePaused(false);
                return;
            }

            IntPtr found;
            bool fullscreen;
            FindGameWindow(out found, out fullscreen);

            bool changed = found != gameWindow || fullscreen != gameFullscreen;
            gameWindow = found;
            gameFullscreen = fullscreen;

            if (changed)
                DebugLog("game window: " + found + " fullscreen=" + fullscreen);

            // Полноэкранную игру не перекрываем: прячем окно до её закрытия.
            bool hide = found != IntPtr.Zero && fullscreen;
            if (hide != gameHidden)
            {
                gameHidden = hide;
                Native.ShowWindow(Handle,
                    hide ? Native.SW_HIDE : Native.SW_SHOWNOACTIVATE);
                lastRedraw = true;
                if (!hide)
                    Present(Now);
            }

            // Держим окно под игрой (поверх остальных окон), а не только
            // в момент обнаружения — игра может переставлять себя сама.
            // Когда игра закрылась, возвращаем питомца на передний план:
            // иначе он остаётся NOTOPMOST и оказывается позади всех окон.
            if (found != IntPtr.Zero || changed)
                ApplyZOrder();

            SetGamePaused(found != IntPtr.Zero && fullscreen);
        }

        private void FindGameWindow(out IntPtr hwnd, out bool fullscreen)
        {
            hwnd = IntPtr.Zero;
            fullscreen = false;

            // Смотрим только активное окно: полноэкранная игра всегда в фокусе,
            // а оверлеи (NVIDIA, Discord и т. п.) не считаем игрой.
            IntPtr foreground = Native.GetForegroundWindow();
            if (foreground == IntPtr.Zero || foreground == Handle)
                return;
            if (!Native.IsWindowVisible(foreground) || Native.IsIconic(foreground))
                return;

            // Служебные окна и оверлеи (NVIDIA, Telegram, мессенджеры)
            // часто растянуты на весь монитор, но игрой не являются.
            int exStyle = Native.GetWindowLong(foreground, Native.GWL_EXSTYLE);
            if ((exStyle & (Native.WS_EX_TOOLWINDOW |
                            Native.WS_EX_NOACTIVATE |
                            Native.WS_EX_LAYERED |
                            Native.WS_EX_NOREDIRECTIONBITMAP)) != 0)
                return;

            int cloaked;
            if (Native.DwmGetWindowAttribute(foreground, Native.DWMWA_CLOAKED,
                    out cloaked, 4) == 0 && cloaked != 0)
                return;

            string className = ClassNameOf(foreground);
            if (IsShellClass(className))
                return;

            Native.RECT rect;
            if (!Native.GetWindowRect(foreground, out rect))
                return;

            Rectangle bounds = new Rectangle(rect.Left, rect.Top,
                rect.Right - rect.Left, rect.Bottom - rect.Top);

            if (!bounds.IntersectsWith(screenBounds))
                return;

            if (CoversMonitor(bounds, screenBounds))
            {
                hwnd = foreground;
                fullscreen = true;
                return;
            }

            if (IsGameClass(className))
            {
                hwnd = foreground;
                fullscreen = false;
            }
        }

        private static string ClassNameOf(IntPtr window)
        {
            StringBuilder builder = new StringBuilder(256);
            Native.GetClassName(window, builder, builder.Capacity);
            return builder.ToString();
        }

        private static bool IsShellClass(string className)
        {
            switch (className)
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "Windows.UI.Core.CoreWindow":
                case "ApplicationManager_DesktopShellWindow":
                    return true;
            }
            return false;
        }

        private static bool IsGameClass(string className)
        {
            string name = className.ToLowerInvariant();
            switch (name)
            {
                case "unitywndclass":
                case "unrealwindow":
                case "sdl_app":
                case "sdl_window":
                case "glfw30":
                case "valve001":
                case "cryengine":
                case "riotwindowclass":
                case "lwjgl":
                case "d3d9":
                case "d3d11":
                case "gamewindow":
                case "khaoswindowclass":
                    return true;
            }
            return name.Contains("game");
        }

        private static bool CoversMonitor(Rectangle bounds, Rectangle monitor)
        {
            return bounds.Left <= monitor.Left + 2 &&
                   bounds.Top <= monitor.Top + 2 &&
                   bounds.Right >= monitor.Right - 2 &&
                   bounds.Bottom >= monitor.Bottom - 2;
        }

        private int HitTest(IntPtr lParam)
        {
            int packed = lParam.ToInt32();
            int cx = (short)(packed & 0xFFFF) - ScreenX;
            int cy = (short)((packed >> 16) & 0xFFFF) - ScreenY;

            if (surface == null)
                return Native.HTCLIENT;
            if (cx < 0 || cy < 0 || cx >= width || cy >= height)
                return Native.HTTRANSPARENT;

            try
            {
                return surface.GetPixel(cx, cy).A > 8
                    ? Native.HTCLIENT
                    : Native.HTTRANSPARENT;
            }
            catch
            {
                return Native.HTCLIENT;
            }
        }

        private void Present(double now)
        {
            // Удерживаем окно поверх остальных, когда игровой режим не
            // отдаёт приоритет игре. Раньше проверка зависела от флага
            // GameMode и после выхода из игры окно навсегда оставалось
            // позади всех окон. При открытом меню не поднимаем питомца,
            // иначе он перекрывает нижние пункты контекстного меню.
            if (!menuPaused && gameWindow == IntPtr.Zero && config.AlwaysOnTop &&
                now - lastTopmostAssert > 2000.0)
            {
                lastTopmostAssert = now;
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }

            // Если поверхность потерялась (сбой при смене модели/размера),
            // пересоздаём её, чтобы питомец не остался пустым окном.
            if (graphics == null)
            {
                try
                {
                    InitSurface();
                    DebugLog("surface re-init");
                }
                catch (Exception ex)
                {
                    DebugLog("surface re-init failed: " + ex.Message);
                    return;
                }
            }

            AnimClip clip = profile.Get(anim);
            if (clip == null)
                return;

            double t = now - animStart;
            if (t < 0) t = 0;

            int count = clip.Count;
            if (count < 1) count = 1;

            int frame;
            if (staticPose)
            {
                frame = staticFrame;
                if (frame >= count) frame = count - 1;
                if (frame < 0) frame = 0;
            }
            else if (mode == "drag")
            {
                frame = clip.FrameMs != null && clip.FrameMs.Length == count
                    ? clip.FrameAt(t, true) : 0;
            }
            else if (mode == "land")
            {
                frame = clip.LandingFrameAt(t, LandingFrameMs);
            }
            else if (anim == "fall")
            {
                // В полёте — только первый кадр.
                frame = 0;
            }
            else if (clip.FrameMs != null && clip.FrameMs.Length == count)
            {
                bool loop = mode != "greet" && mode != "sit" && anim != "jump";
                frame = clip.FrameAt(t, loop);
            }
            else
            {
                double duration = clip.DurationMs > 1 ? clip.DurationMs : 1000.0;
                if (anim == "stand")
                    duration *= 2.0;
                if (mode == "sit")
                    duration = Math.Max(100.0, count * 100.0);
                double pos = t * count / duration;
                bool loop = mode != "greet" && mode != "sit" && anim != "jump";
                if (loop)
                {
                    frame = ((int)Math.Floor(pos)) % count;
                }
                else
                {
                    frame = (int)Math.Floor(pos);
                    if (frame >= count) frame = count - 1;
                }
            }

            bool flip = direction < 0;
            bool redraw = lastRedraw || frame != lastFrame || flip != lastFlip ||
                          anim != lastAnimKey;

            try
            {
                if (redraw)
                {
                    DrawFrame(frame, flip);
                    lastFrame = frame;
                    lastFlip = flip;
                    lastAnimKey = anim;
                    lastRedraw = false;
                }

                int px = ScreenX;
                int py = ScreenY;
                if (!redraw && px == lastUlwX && py == lastUlwY &&
                    width == lastUlwW && height == lastUlwH)
                    return;

                Native.POINT point = new Native.POINT();
                point.X = px;
                point.Y = py;

                Native.SIZE size = new Native.SIZE();
                size.CX = width;
                size.CY = height;

                Native.POINT source = new Native.POINT();
                source.X = 0;
                source.Y = 0;

                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.BlendOp = 0;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = 1;

                if (!Native.UpdateLayeredWindow(Handle, screenDc, ref point,
                        ref size, memDc, ref source, 0, ref blend,
                        Native.ULW_ALPHA))
                {
                    DebugLog("UpdateLayeredWindow failed");
                    DestroySurface();
                    return;
                }

                lastUlwX = px;
                lastUlwY = py;
                lastUlwW = width;
                lastUlwH = height;
            }
            catch (Exception ex)
            {
                DebugLog("present failed: " + ex.Message);
                DestroySurface();
            }
        }

        private void DrawFrame(int frame, bool flip)
        {
            AnimClip clip = profile.Get(anim);
            if (clip == null)
                return;

            if (frame < 0) frame = 0;
            if (frame >= clip.Count) frame = clip.Count - 1;

            int sourceX = frame * profile.FrameWidth;
            int sourceY = (clip.Line - 1) * profile.FrameHeight;

            graphics.Clear(Color.Transparent);
            bool transformed = false;
            if (flip)
            {
                graphics.TranslateTransform(width, 0);
                graphics.ScaleTransform(-1, 1);
                transformed = true;
            }

            graphics.DrawImage(profile.Sheet,
                new Rectangle(0, 0, width, height),
                sourceX, sourceY, profile.FrameWidth, profile.FrameHeight,
                GraphicsUnit.Pixel, imageAttributes);

            if (transformed)
                graphics.ResetTransform();
        }

        private void BeginDrag()
        {
            DebugLog("BeginDrag");
            dragStartMode = mode;
            dragStartAnim = anim;
            CancelTravel("перетаскивание");
            dragging = true;
            Point cursor = Cursor.Position;
            grabX = cursor.X - ScreenX;
            grabY = cursor.Y - ScreenY;
            dragDownTime = Now;
            dragTravel = 0;
            lastMovePoint = cursor;
            lastMoveTime = Now;
            velocityX = 0;
            velocityY = 0;

            mode = "drag";
            SetAnim("drag");
            Native.SetCapture(Handle);
            Present(Now);
        }

        private void UpdateDrag()
        {
            Point cursor = Cursor.Position;
            double nx = cursor.X - work.Left - grabX;
            double ny = cursor.Y - work.Top - grabY;

            // Во время перетаскивания можно выходить за края экрана.
            double dx = nx - x;
            double dy = ny - y;
            x = nx;
            y = ny;
            dragTravel += Math.Abs(dx) + Math.Abs(dy);

            double now = Now;
            double dt = now - lastMoveTime;
            if (dt > 4.0)
            {
                double nvx = (cursor.X - lastMovePoint.X) * 1000.0 / dt;
                double nvy = (cursor.Y - lastMovePoint.Y) * 1000.0 / dt;
                velocityX = velocityX * 0.55 + nvx * 0.45;
                velocityY = velocityY * 0.55 + nvy * 0.45;
                lastMovePoint = cursor;
                lastMoveTime = now;
            }

            if (dx > 2) direction = 1;
            else if (dx < -2) direction = -1;

            if (config.DragMonitors)
            {
                TrySwitchMonitor();
            }
            else
            {
                // «Переход между мониторами» выключен — не даём утащить
                // питомца за пределы текущего монитора.
                double maxX = Math.Max(0, work.Width - width);
                double maxY = Math.Max(0, work.Height - height);
                if (x < 0) x = 0;
                else if (x > maxX) x = maxX;
                if (y < 0) y = 0;
                else if (y > maxY) y = maxY;
            }

            Present(now);
        }

        private void TrySwitchMonitor()
        {
            int absX = ScreenX;
            int absY = ScreenY;
            Rectangle petRect = new Rectangle(absX, absY, width, height);

            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].Bounds == screenBounds)
                    continue;

                Rectangle bounds = screens[i].Bounds;
                if (petRect.Left >= bounds.Left &&
                    petRect.Right <= bounds.Right &&
                    petRect.Top >= bounds.Top &&
                    petRect.Bottom <= bounds.Bottom)
                {
                    DebugLog("drag to screen " + i);
                    currentScreen = screens[i];
                    screenBounds = bounds;
                    work = AreaOf(currentScreen);
                    x = absX - work.Left;
                    y = absY - work.Top;
                    config.Screen = i;
                    lastRedraw = true;
                    try
                    {
                        config.Save();
                    }
                    catch
                    {
                    }
                    return;
                }
            }
        }

        private void EndDrag()
        {
            if (!dragging)
                return;

            dragging = false;
            Native.ReleaseCapture();

            double now = Now;
            bool wasClick = dragTravel < 6.0 && now - dragDownTime < 600.0;
            if (wasClick)
            {
                DebugLog("EndDrag click (was " + dragStartMode + "/" +
                    dragStartAnim + ")");
                HandleClick();
                return;
            }

            // Привязанность к окну снимаем только при настоящем
            // перетаскивании: обычный клик не должен ронять питомца с окна.
            DetachWindow(false);

            pendingGreet = false;
            DebugLog("EndDrag throw travel=" + dragTravel + " vx=" + velocityX +
                " vy=" + velocityY);

            double vx = velocityX;
            double vy = velocityY;
            if (now - lastMoveTime > 180.0)
            {
                vx = 0;
                vy = 0;
            }
            double maxSpeed = 1900.0 * scale;
            if (vx > maxSpeed) vx = maxSpeed;
            if (vx < -maxSpeed) vx = -maxSpeed;
            if (vy > maxSpeed) vy = maxSpeed;
            if (vy < -maxSpeed) vy = -maxSpeed;

            if (Math.Abs(vx) > 60) direction = vx > 0 ? 1 : -1;

            // После отпускания питомец возвращается в границы экрана.
            double maxX = Math.Max(0, work.Width - width);
            if (x < 0) x = 0;
            else if (x > maxX) x = maxX;

            double floor = work.Height - height;
            if (y < 0) y = 0;
            else if (y > floor) y = floor;

            if (config.WindowClimbing && TryAttachAtDrop(now))
            {
                Present(now);
                return;
            }

            double tolerance = 6.0 * scale;
            bool touchTop = y <= tolerance;
            bool touchLeft = x <= tolerance;
            bool touchRight = x + width >= work.Width - tolerance;

            // Если отпустили у стены или потолка — цепляемся и ползём.
            if (touchTop)
            {
                GrabCeiling(now);
                Present(now);
                return;
            }
            if (touchLeft)
            {
                GrabWall(-1, now);
                Present(now);
                return;
            }
            if (touchRight)
            {
                GrabWall(1, now);
                Present(now);
                return;
            }

            if (y >= floor - 0.5 && Math.Abs(vy) < 40 && Math.Abs(vx) < 40)
            {
                SetStand();
                Present(now);
                return;
            }

            mode = "fall";
            SetAnim("fall");
            flyVx = vx;
            flyVy = vy;
            bounced = false;
            Present(now);
        }

        private void HandleClick()
        {
            if (attachedWindow != IntPtr.Zero && attachedSurface == "top")
            {
                Greet();
                return;
            }

            double tolerance = 5.0 * scale;
            bool onFloor = y + height >= work.Height - tolerance;

            // Клик в воздухе: не замораживаем падение, приветствие — после
            // приземления.
            if (string.Equals(dragStartMode, "fall", StringComparison.Ordinal))
            {
                pendingGreet = true;
                mode = "fall";
                string fallAnim = string.Equals(dragStartAnim, "jump",
                    StringComparison.Ordinal) ? "jump" : "fall";
                SetAnim(fallAnim);
                DebugLog("click in air: fall, greet after landing");
                Present(Now);
                return;
            }

            // Клик на стене или потолке: отпускаем поверхность и падаем,
            // приветствие — после приземления.
            bool clinging = !onFloor && (y <= tolerance ||
                x <= tolerance || x + width >= work.Width - tolerance);
            if (clinging)
            {
                pendingGreet = true;
                mode = "fall";
                SetAnim("fall");
                flyVx = 0;
                flyVy = 0;
                bounced = false;
                DebugLog("click on surface: drop, greet after landing");
                Present(Now);
                return;
            }

            // На всякий случай: если питомец оказался в воздухе не в режиме
            // падения, тоже сначала падаем, а не зависаем с приветствием.
            if (!onFloor)
            {
                pendingGreet = true;
                StartFall(Now);
                Present(Now);
                return;
            }

            Greet();
        }

        private void GrabWall(int side, double now)
        {
            double maxX = Math.Max(0, work.Width - width);
            double floor = work.Height - height;

            x = side < 0 ? 0 : maxX;
            if (y < 0) y = 0;
            if (y > floor) y = floor;

            flyVx = 0;
            flyVy = 0;
            bounced = false;
            direction = side < 0 ? -1 : 1;

            DebugLog("grab wall " + side + " y=" + Math.Round(y));
            Climb(now);
        }

        private void GrabCeiling(double now)
        {
            double maxX = Math.Max(0, work.Width - width);

            if (x < 0) x = 0;
            if (x > maxX) x = maxX;
            y = 0;

            flyVx = 0;
            flyVy = 0;
            bounced = false;

            DebugLog("grab ceiling x=" + Math.Round(x));
            Crawl(now);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Native.WM_PAINT:
                    // Окно рисуется через UpdateLayeredWindow, обычная
                    // отрисовка не нужна. Но область обновления обязательно
                    // нужно подтвердить: иначе Windows бесконечно генерирует
                    // WM_PAINT, загружает поток на 100% и не даёт сработать
                    // таймеру — питомец «замерзает».
                    Native.ValidateRect(Handle, IntPtr.Zero);
                    return;

                case Native.WM_ERASEBKGND:
                    m.Result = (IntPtr)1;
                    return;

                case Native.WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)Native.MA_NOACTIVATE;
                    return;

                case Native.WM_SETCURSOR:
                    Native.SetCursor(Cursors.Hand.Handle);
                    m.Result = (IntPtr)1;
                    return;

                case Native.WM_NCHITTEST:
                    m.Result = (IntPtr)HitTest(m.LParam);
                    return;

                case Native.WM_LBUTTONDOWN:
                    DebugLog("WM_LBUTTONDOWN");
                    if (!dragging)
                        BeginDrag();
                    return;

                case Native.WM_MOUSEMOVE:
                    if (dragging)
                        UpdateDrag();
                    return;

                case Native.WM_LBUTTONUP:
                    DebugLog("WM_LBUTTONUP");
                    EndDrag();
                    return;

                case Native.WM_CAPTURECHANGED:
                    DebugLog("WM_CAPTURECHANGED dragging=" + dragging);
                    if (dragging)
                    {
                        dragging = false;
                        DetachWindow(false);
                        mode = "fall";
                        SetAnim("fall");
                        flyVx = 0;
                        flyVy = 0;
                        bounced = false;
                    }
                    return;

                case Native.WM_RBUTTONUP:
                    DebugLog("WM_RBUTTONUP handler=" + (RightClicked != null));
                    if (RightClicked != null)
                        RightClicked();
                    return;

                case Native.WM_DISPLAYCHANGE:
                case Native.WM_SETTINGCHANGE:
                    lastWorkCheck = -100000.0;
                    return;

                case Native.WM_DESTROY:
                    Native.PostQuitMessage(0);
                    return;
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (timer != null)
            {
                timer.Stop();
                timer.Dispose();
                timer = null;
            }
            if (Handle != IntPtr.Zero)
                DestroyHandle();
            DestroySurface();
        }
    }
}
