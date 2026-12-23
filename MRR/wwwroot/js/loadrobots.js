
var CurrentPlayer = 0;
var CurrentLine = 0;
var datapacket = null;
var lastPlayerCount = 0;

// Tap the "F/E/C" column header to spell it out, tap again to abbreviate.
var flagsHeaderExpanded = false;

function toggleFlagsHeader() {
    flagsHeaderExpanded = !flagsHeaderExpanded;
    document.getElementById('flagsHeader').innerText = flagsHeaderExpanded ? 'Flag Energy Cards' : 'F/E/C';
}

// ── Phone login ──────────────────────────────────────────────────────────────
// Closed system: the cookie itself is the identity (a seat number, or the GM code) -- no
// server round trip, no password, and no name is ever asked for. A player's identity is their
// seat, typed into a single text box (attemptSeatLogin(), #loginModal): that seat cookie is
// what this section matches against whichever robot currently has that PlayerSeat, for as long
// as the game runs. Typing the GM code into the same box instead logs in as GM, who is
// unrestricted. The same box (and the same cookie) is reused by the GameState==1 setup screen
// below to claim a seat the first time -- see showSetupScreen().
var LOGIN_COOKIE = "mrr_seat";
var GM_CODE = "0555";
var GM_INDEX_CODE = "0556"; // opens gmindex.html (the GM status page) instead of logging in here
var IsGM = false;
var LoggedInRobotID = null; // set once the cookie's seat matches a robot in the current game

function getCookie(name) {
    var match = document.cookie.match(new RegExp('(?:^|; )' + name + '=([^;]*)'));
    return match ? decodeURIComponent(match[1]) : null;
}

function setLoginCookie(value) {
    var oneYear = 60 * 60 * 24 * 365;
    document.cookie = LOGIN_COOKIE + '=' + encodeURIComponent(value) + '; path=/; max-age=' + oneYear + '; samesite=lax';
}

// Reads the GM-ness straight off the cookie, without going through applyLogin() -- needed to
// decide GM vs. seat-claim screen during GameState==1, before applyLogin() itself runs.
function isGmCookie() {
    return getCookie(LOGIN_COOKIE) === GM_CODE;
}

function showLogin() {
    document.getElementById('loginModal').style.display = 'block';
}

function hideLogin() {
    document.getElementById('loginModal').style.display = 'none';
}

// Robot colors (RobotColor) come from the DB as bare hex ("ff0000"), no leading '#'.
// Pass null/undefined to fall back to the page's default background (GM, or not logged in).
function setPageBackground(hexColor) {
    document.body.style.backgroundColor = hexColor ? ('#' + hexColor) : '';
}

// The one login box (#loginModal) handles both cases: the GM code, or a seat number. Used both
// for the normal mid-game login gate (applyLogin()'s fallback below) and to claim a seat the
// first time during the GameState==1 setup screen (see showSetupScreen()).
function attemptSeatLogin() {
    var value = document.getElementById('seatLoginInput').value.trim();
    var errorMsg = document.getElementById('loginError');

    // gmindex.html sets its own GM cookie, so just go there.
    if (value === GM_INDEX_CODE) {
        window.location.href = 'gmindex.html';
        return;
    }

    if (value === GM_CODE) {
        errorMsg.style.display = 'none';
        setLoginCookie(GM_CODE);
        refreshAfterLogin();
        return;
    }

    var seat = parseInt(value, 10);
    if (!value || isNaN(seat) || seat < 1) {
        errorMsg.style.display = '';
        return;
    }
    errorMsg.style.display = 'none';
    setLoginCookie(String(seat));
    refreshAfterLogin();
}

// Re-renders whichever view the current game state calls for, right after a login box submit
// changes the cookie -- GameState==1's setup screen reads the cookie itself (showSetupScreen()),
// everything else goes through the normal applyLogin() match-against-PlayerSeat path. GM doesn't
// claim a seat, so logging in as GM during setup shows the normal main screen immediately
// instead of waiting for the next broadcast to replace the seat-claim screen.
function refreshAfterLogin() {
    if (!datapacket) { applyLogin(); return; }

    if (datapacket.gamestate === 1) {
        if (isGmCookie()) {
            hideSetupScreen();
            applyLogin();
            showall();
            showplayerprogram(CurrentLine);
        } else {
            showSetupScreen();
        }
        return;
    }

    applyLogin();
}

// Reconciles the seat cookie against the robots in the *current* game -- called on every
// datapacket update (outside GameState==1, see the listener at the bottom of this file), not
// just once, since a new game can hand out seats differently and a phone's cookie needs to
// track whichever robot its seat currently belongs to, not a fixed RobotID.
function applyLogin() {
    if (!datapacket || !datapacket.robots) return;

    var cookieVal = getCookie(LOGIN_COOKIE);

    if (cookieVal === GM_CODE) {
        IsGM = true;
        LoggedInRobotID = null;
        hideLogin();
        setPageBackground(null); // GM isn't any one robot's color
        return;
    }

    var seat = cookieVal !== null ? parseInt(cookieVal, 10) : null;
    var rbt = seat !== null ? datapacket.robots.find(r => r.PlayerSeat === seat) : null;
    if (rbt) {
        IsGM = false;
        LoggedInRobotID = rbt.RobotID;
        hideLogin();
        setPageBackground(rbt.RobotColor);
        // Just point CurrentLine at our own row -- don't render here. On a fresh page load
        // with an already-matching cookie, this runs on the very first datapacket, before
        // buildPlayerRows() (called from showall(), right after this) has ever cloned the
        // card <img> elements out of <template id="showProgramTemplate">; calling
        // showplayerprogram() this early would hit null elements and throw, aborting the
        // rest of the datapacket listener (including showall() itself). The listener's own
        // trailing showplayerprogram(CurrentLine) call renders once those elements exist.
        CurrentLine = rbt.Priority;
        CurrentPlayer = rbt.RobotID;
        return;
    }

    // No cookie, or our seat doesn't match any robot in the current game (cleared via the GM's
    // "Clear Cookies" action, a fresh phone joining mid-game, or a genuinely stale cookie). This
    // does NOT delete the cookie -- it just means we're not GM and have nothing to show yet --
    // the login box shown here lets the player re-enter their seat number (or the GM code)
    // themselves rather than needing the "5 taps on Robot" logout screen.
    IsGM = false;
    LoggedInRobotID = null;
    setPageBackground(null);
    showLogin();
}

// ── Direction picker ─────────────────────────────────────────────────────────
// The Direction1.png arrow loops through the 4 facing directions (Up/Right/Down/Left,
// matching MRR.Contracts.Direction's int values 1-4) for whichever robot's hand is currently
// shown. PositionValid is a 3-state flag (DataService.Players.cs has the authoritative
// comment): 0=not set, 1=user set, 2=locked -- GameController.NextState()'s state 4->5 gate
// (AllRobotDirectionsChosen/LockAllRobotDirections) refuses to advance while any robot is
// still 0, then locks every robot to 2 once the turn starts executing, at which point the
// picker disappears everywhere, even in GM mode, until a reboot resets a specific robot's
// PositionValid back to 0 the same way a fresh respawn already does.
//
// For a normal player (and for GM before tapping into GM view, see isGmModeActive below) the
// row is shown only while PositionValid is 0, and "Set Direction" always confirms (sends 1).
// In GM view the row stays visible for 0 or 1 (still hidden at 2, same as everyone), and the
// same button instead toggles between 0 and 1, so GM can flip a robot back to "not yet
// chosen" for testing/admin purposes. Cycling always just writes CurrentPosDir (command 4)
// without touching PositionValid either way.
var DIRECTION_DEGREES = { 1: 0, 2: 90, 3: 180, 4: 270 }; // Up, Right, Down, Left
var pendingDirection = null;         // Direction int (1-4) currently shown on the arrow
var directionPickerForRobotID = null; // which robot pendingDirection belongs to
var lastDirectionTapTime = 0;        // Date.now() of this device's last arrow tap
var DIRECTION_TAP_HOLD_MS = 1500;
var directionEditable = false;       // false: the arrow is only shown, tapping it does nothing

// GM's extra powers here only kick in once they've tapped into GM view (see "GM view"
// section below) -- logged in as GM but still on the plain player view behaves exactly like
// a player.
function isGmModeActive() {
    return IsGM && gmViewActive;
}

function cycleDirection() {
    if (!directionEditable) return;
    lastDirectionTapTime = Date.now();
    pendingDirection = (pendingDirection % 4) + 1; // 1->2->3->4->1
    renderDirectionArrow();
    SendUpdate(4, CurrentPlayer, pendingDirection);
}

function confirmDirection() {
    var rbt = datapacket.robots.find(r => r.RobotID === CurrentPlayer);
    var newValid = (isGmModeActive() && rbt && rbt.PositionValid) ? 0 : 1;
    SendUpdate(5, CurrentPlayer, newValid);
}

// Rotates the on-screen arrow relative to this player's own seat orientation
// (DirectionAdjustment -- SeatOrientation.Direction, denormalized onto
// Robots.DirectionAdjustment) rather than showing the raw board-absolute direction. So the
// arrow reads correctly for whichever physical side of the table this seat sits on -- the
// stored value sent to the server is still always the real absolute Direction.
//
// DirectionAdjustment is a Direction enum value (SeatOrientation.Direction), looked up through
// the same DIRECTION_DEGREES table used for the robot's own facing.
//
// Logged in as GM, no adjustment is applied (the GM isn't sitting at any one seat), so the
// arrow shows the raw board-absolute direction -- this is IsGM, not isGmModeActive(), so it
// holds whether or not the GM has tapped into GM view.
function renderDirectionArrow() {
    var rbt = datapacket.robots.find(r => r.RobotID === CurrentPlayer);
    var seatAdjustment = IsGM ? 0 : (DIRECTION_DEGREES[(rbt && rbt.DirectionAdjustment) || 1] || 0);
    var degrees = (DIRECTION_DEGREES[pendingDirection] + seatAdjustment) % 360;
    document.getElementById('directionBtn').style.transform = 'rotate(' + degrees + 'deg)';
}

function updateDirectionPicker(rbt) {
    var row = document.getElementById('directionPickerRow');
    var gmMode = isGmModeActive();
    // PositionValid: 0=not set, 1=user set, 2=locked (the turn using it already started
    // executing -- GameController.NextState()'s state 4->5 gate). The arrow shows while the
    // direction isn't locked (0 or 1) or the robot is respawning (RespawnLetter is the respawn
    // square's letter while RespawnID > 0, otherwise the robot ID). Only 0 can be changed and
    // confirmed -- plus 1 in GM view, where the button clears it back to 0; otherwise the
    // arrow is display-only and the button is hidden.
    var respawning = /^[A-Z]$/.test(rbt.RespawnLetter || '');
    if (!respawning && rbt.PositionValid >= 2) {
        row.style.display = 'none';
        pendingDirection = null;
        directionPickerForRobotID = null;
        directionEditable = false;
        return;
    }
    row.style.display = '';
    directionEditable = rbt.PositionValid === 0 || (gmMode && rbt.PositionValid === 1);
    document.getElementById('directionBtn').style.cursor = directionEditable ? 'pointer' : 'default';
    var confirmBtn = document.getElementById('directionConfirmBtn');
    confirmBtn.style.display = directionEditable ? '' : 'none';
    confirmBtn.textContent =
        (gmMode && rbt.PositionValid) ? 'Clear Direction' : 'Set Dir: ' + rbt.RespawnLetter;
    // Follow the server's CurrentPosDir so a change made on another device (GM screen, the
    // GM's own phone) shows up here too -- except just after a tap on this device, so a
    // broadcast landing between two quick taps doesn't snap the arrow back to a stale value.
    // Switching to a different robot always reseeds.
    if (directionPickerForRobotID !== rbt.RobotID ||
        Date.now() - lastDirectionTapTime >= DIRECTION_TAP_HOLD_MS) {
        directionPickerForRobotID = rbt.RobotID;
        pendingDirection = rbt.Dir || 1;
    }
    renderDirectionArrow();
}

// ── GM view ──────────────────────────────────────────────────────────────────
// GM logs in the same as any player (js/loadrobots.js login section) and by default sees the
// plain player view. Tapping the game-message title flips a GM-only "GM view" that reveals
// extra controls (the Robot-header game-state menu, and Status becoming a per-robot connect
// button) without hiding anything a player already sees.
var gmViewActive = false;
var CONNECT_STATUS_CONNECTED = 22; // tPlayerStatus.RobotConnected (MRR.Contracts/PlayerState.cs)

function toggleGmView() {
    if (!IsGM) return;
    gmViewActive = !gmViewActive;
    if (!gmViewActive) {
        document.getElementById('gmMenu').style.display = 'none';
        closeGmSubmenus();
    }
    showall();
    showplayerprogram(CurrentLine); // refresh the direction picker's GM-mode visibility/label immediately
}

function toggleGmMenu() {
    if (!IsGM || !gmViewActive) return;
    var menu = document.getElementById('gmMenu');
    var wasOpen = menu.style.display === 'block';
    menu.style.display = wasOpen ? 'none' : 'block';
    if (wasOpen) closeGmSubmenus();
}

// Hides the GM menu's nested submenus. "All Connections" and "Right Panel" exist only on
// gmindex.html, so each is looked up rather than assumed.
function closeGmSubmenus() {
    ['programScreenSubmenu', 'allConnectionsSubmenu', 'rightPanelSubmenu'].forEach(function (id) {
        var submenu = document.getElementById(id);
        if (submenu) submenu.style.display = 'none';
    });
}

// "Program Screen" submenu (Enable/Disable) nested under the GM menu -- see gmSetRobotScreen()
// below, which hits GameController.UseRobotScreen via /api/settings/robot-screen.
function toggleProgramScreenSubmenu() {
    var submenu = document.getElementById('programScreenSubmenu');
    submenu.style.display = (submenu.style.display === 'block') ? 'none' : 'block';
}

// GET /api/settings/robot-screen?enabled=true|false (Program.cs) flips
// GameController.UseRobotScreen, which gates whether RobotScreenUI runs at all.
function gmSetRobotScreen(enabled) {
    closeGmSubmenus();
    document.getElementById('gmMenu').style.display = 'none';
    fetch('/api/settings/robot-screen?enabled=' + enabled).catch(err => console.error(err.toString()));
}

// Hidden logout gesture: 5 taps on the "Robot" header within 10 seconds opens logout.html.
// Replaces a visible Log Out button/link -- there's no per-player action to gate it behind
// otherwise (a seat cookie has no "log out" button of its own), so this stays out of the way
// for the one normal tap (GM menu toggle, still handled below) while still being reachable by
// anyone, GM or player.
var robotHeaderTapTimes = [];
function handleRobotHeaderTap() {
    var now = Date.now();
    robotHeaderTapTimes.push(now);
    robotHeaderTapTimes = robotHeaderTapTimes.filter(function (t) { return now - t <= 10000; });
    if (robotHeaderTapTimes.length >= 5) {
        robotHeaderTapTimes = [];
        window.location.href = 'logout.html';
        return;
    }
    // index.html: the view menu, unless the GM view is on. gmindex.html has only the GM menu.
    if (document.getElementById('viewMenu') && !(IsGM && gmViewActive)) toggleViewMenu();
    else toggleGmMenu();
}

// Close the GM menu on an outside tap rather than leaving it open over the rest of the page.
document.addEventListener('click', function (ev) {
    var menu = document.getElementById('gmMenu');
    if (menu && menu.style.display === 'block' && !menu.contains(ev.target) && ev.target.id !== 'robotHeader') {
        menu.style.display = 'none';
        closeGmSubmenus();
    }
    var viewMenu = document.getElementById('viewMenu');
    if (viewMenu && viewMenu.style.display === 'block' && !viewMenu.contains(ev.target) && ev.target.id !== 'robotHeader') {
        viewMenu.style.display = 'none';
    }
});

// Start Game / Next State / End Game -- the same /api/state/{action} routes gmindex.html's
// links already use.
function gmAction(action) {
    document.getElementById('gmMenu').style.display = 'none';
    fetch('/api/state/' + action).catch(err => console.error(err.toString()));
}

// "All Connections" submenu (Connect/Disconnect) nested under gmindex.html's GM menu.
function toggleAllConnectionsSubmenu() {
    var submenu = document.getElementById('allConnectionsSubmenu');
    submenu.style.display = (submenu.style.display === 'block') ? 'none' : 'block';
}

// GET /api/robot/connect/all or /api/robot/disconnect/all (Program.cs) -- every robot at once,
// via GameController.ConnectToAllRobots/DisconnectAllRobots.
function gmConnectAll(connect) {
    closeGmSubmenus();
    document.getElementById('gmMenu').style.display = 'none';
    fetch('/api/robot/' + (connect ? 'connect' : 'disconnect') + '/all')
        .catch(err => console.error(err.toString()));
}

function toggleRobotConnect(robotId, isConnected) {
    fetch('/api/robot/' + (isConnected ? 'disconnect' : 'connect') + '/' + robotId)
        .catch(err => console.error(err.toString()));
}

// One closure per row's status-cell onclick, so each captures its own robotId/isConnected
// instead of all rows sharing whatever the loop variable last held.
function makeConnectHandler(robotId, isConnected) {
    return function () { toggleRobotConnect(robotId, isConnected); };
}

// ── GM: start a game ─────────────────────────────────────────────────────────
// #gmtable (shown/hidden by showall() below, only in GM mode while no game is running) lets
// GM pick a GameData row by its Description and start it. The list rarely changes mid-session,
// so it's fetched once and cached rather than refetched on every broadcast. The picker starts on
// the game the server has loaded (`current` in the /api/gamedata reply), as the GM station's does.
var gameDataOptions = null; // [{GameDataID, Description}, ...] once loaded

function loadGameDataOptions() {
    fetch('/api/gamedata')
        .then(r => r.json())
        .then(data => {
            gameDataOptions = data.games || [];
            document.getElementById('gameDataSelect').innerHTML = gameDataOptions
                .map(g => "<option value='" + g.GameDataID + "'>" + g.Description + "</option>")
                .join('');
            // Start on the game the server has loaded (absent/0 from an older server: keep the first).
            if (data.current && gameDataOptions.some(g => g.GameDataID === data.current))
                document.getElementById('gameDataSelect').value = String(data.current);
        })
        .catch(err => console.error(err.toString()));
}

// Same /api/state/{action}/{parameter1} route gmAction() above uses for the plain "Start
// Game" menu button, just with the selected GameData row's ID as the parameter -- see
// GameController.LoadGameData, called from Program.cs's "startgame" case.
function startSelectedGame() {
    var gameDataID = document.getElementById('gameDataSelect').value;
    if (!gameDataID) return;
    fetch('/api/state/startgame/' + gameDataID).catch(err => console.error(err.toString()));
}

function buildPlayerRows(robots) {
    if (robots.length === lastPlayerCount) return;
    lastPlayerCount = robots.length;

    var showProgramContent = document.getElementById('showProgramTemplate').innerHTML;
    var html = '';
    for (var i = 0; i < robots.length; i++) {
        var rid = i + 1;
        var showProgramTd = i === 0
            ? "<td align=center rowspan='" + robots.length + "' bgcolor='#e0e0e0' id='showprogram'>" + showProgramContent + "</td>"
            : '';
        html += "<tr id='tr" + rid + "'>" +
            "<td align=center><button class='button' id='button" + rid + "' style='background-color:e0e0e0; color:000000' onclick='showplayerprogram(" + rid + ");'>--</button></td>" +
            "<td align=center id='flags" + rid + "' bgcolor='#e0e0e0'>--</td>" +
            "<td align=center id='playerstatus" + rid + "'>--</td>" +
            showProgramTd +
            "</tr>";
    }
    document.getElementById('playerRows').innerHTML = html;
}

function showplayerprogram(pl) // show program for this line
{
    robots = datapacket.robots;
    var rbt = robots.find(r => r.Priority === pl);
    if (!rbt) return;

    // Closed system, but still only show a phone its own hand: GM can look at any row,
    // a logged-in player cannot switch away from theirs.
    if (!IsGM && LoggedInRobotID !== null && rbt.RobotID !== LoggedInRobotID) return;

    CurrentLine = pl;
    CurrentPlayer = rbt.RobotID;
    var dealt = displayedDealt(rbt).split(",");
    var played = rbt.CardsPlayed.split(",");
    var executed = rbt.StatusToShow.split(",");
//    var messagetype = rbt.msgtype;
    var message = rbt.PlayerMsg;

    //console.log("Robot:" ,CurrentLine, " line: ", pl );

    for(var i=0;i<5;i++)
    {
//            console.log("played:" ,i,played[i] );
        var card = document.getElementById("Played" + i);
        //var cardimg = "images/Blank.png";
        var cardimg = "images/type0.png";
        var cardtag = 0;
        if (i<played.length && played[i]!="") 
        {
            cardimg = "images/type" + played[i] + ".png";
            cardtag = played[i];
            //console.log(executed);
            //if (executed[i].length == 1 && executed[i] != "X" && executed[i] != null)
            //{
                //document.getElementById("CardCell" + i).style.backgroundColor = "ccccff";
            //}
        }
        card.src = cardimg;
        card.tag = cardtag;
        card.loc = i+1;
        card.cid = -1;
    }

    for(var i=0;i<10;i++)
    {
        var card = document.getElementById("Dealt" + i);
        //var cardimg = "images/Blank.png";
        var cardimg = "images/type0.png";
        var cardtag = 0;
        if (i<dealt.length && dealt[i]!="") 
        {
            cardimg = "images/type" + dealt[i] + ".png";
            cardtag = dealt[i];
        }
        card.src = cardimg;
        card.tag = cardtag;
        card.loc = -1;
        card.cid = Number(cardtag);
    }

    updateSaveButton(rbt);

    var active = canProgram();
    // Show My Deck ('spam') is the Program Cards view with the deck rows (deckBody) under it.
    var deckView = rightPanelView === 'spam';
    var handView = rightPanelView === 'program' || deckView;
    var cardsView = handView || rightPanelView === 'shutdown';
    showRow("PlayedRow", cardsView);
    showRow("PlayedSpacer", cardsView);
    showRow("DealtRow1", active && handView);
    showRow("DealtRow2", active && handView);
    showRow("extrasRow", active && rightPanelView === 'shutdown');
    showRow("shutDownNotNowRow", !active && rightPanelView === 'shutdown');
    showRow("deckBody", deckView);
    if (deckView) updateDeckView(rbt);

    var showmessage = "display: none;";
    //console.log("Message:", message);

    if (message!="" && message != "undefined")
    {
        showmessage = "";
        document.getElementById("btnMessagebox").textContent = message;
    }
    document.getElementById("messagetable").style = showmessage;
    document.getElementById("messagetablespace").style = showmessage;

    updateDirectionPicker(rbt);
    updateShutDownButton(rbt);
    fitProgramScroll(); // the rows shown may have changed height
}

// ── Last player's Save button ────────────────────────────────────────────────
// CurrentGameData LastPlayerSave setting: the server names the last human to finish programming
// (datapacket.saverobotid, DataService.SaveButtonRobotID) and only that robot's phone shows a
// Save button, in dealt-card slot 10 (always empty: 9 cards are dealt). The turn waits for it
// (DataService.LastPlayerSaved). Greyed out until this robot is Ready; the server also ignores a
// Save from any other robot.
function lastPlayerSaveShown(rbt) {
    return !!datapacket && datapacket.gamestate === 4 && !!datapacket.saverobotid
        && datapacket.saverobotid === rbt.RobotID;
}

function updateSaveButton(rbt) {
    var btn = document.getElementById('saveProgramBtn');
    if (!btn) return;
    var show = lastPlayerSaveShown(rbt);
    var ready = rbt.StatusID === 4;
    btn.style.display = show ? '' : 'none';
    document.getElementById('Dealt9').style.display = show ? 'none' : '';
    btn.disabled = !ready;
    btn.style.backgroundColor = ready ? '#008000' : '#a0a0a0';
    btn.style.color = '#ffffff';
}

function saveProgram() {
    var btn = document.getElementById('saveProgramBtn');
    if (!btn || btn.disabled) return;
    SendUpdate(8, CurrentPlayer);
}

// ── Shutdown toggle ──────────────────────────────────────────────────────────
// Shown only while programming (GameState 4) and not once the program is locked. The server
// (DataService.ToggleShutDown) enforces the same rule; ShutDown 2 = shut down this turn.
var SHUT_DOWN_CURRENTLY = 2; // tShutDown.Currently (MRR.Contracts/PlayerState.cs)
var SHUT_DOWN_SIT_OUT = 5;    // tShutDown.SitOut: set by the GM, shut down every turn until cleared

// The browser only has OK/Cancel (no yes/no popup), so confirm() it is. Asked only when turning
// shut down on; cancelling an already-set shut down just goes through.
var SHUT_DOWN_PROMPT =
    'Do you wish to shut down for the current turn?  At the start of the turn, all your spam ' +
    'cards will be discarded.  Your first five cards will be put in your program for you.';

function toggleShutDown() {
    if (isComputerSeat()) return;
    var rbt = datapacket && datapacket.robots.find(function (r) { return r.RobotID === CurrentPlayer; });
    var turningOn = !rbt || (rbt.ShutDown !== SHUT_DOWN_CURRENTLY && rbt.ShutDown !== SHUT_DOWN_SIT_OUT);
    if (turningOn && !confirm(SHUT_DOWN_PROMPT)) return;
    SendUpdate(6, CurrentPlayer);
}

// ── Right-hand panel views (index.html's ☰ menu, gmindex.html's "Right Panel") ──
// 'off'      -- no cards at all; messages and the direction picker still show (gmindex.html's
//               default)
// 'program'  -- the program registers + dealt hand (index.html's default)
// 'shutdown' -- the program registers + the "extras" panel: the Shut Down toggle now; Haywire
//               and option cards are meant to be added here later
// 'spam'     -- "Show My Deck": the 'program' view, then the card/Spam count, the deck, the
//               discard pile (/api/cards/{robotId}) and the last hand (/api/history/turn)
// Only a view setting for this device -- nothing is sent to the server. Each page's menu items
// are id'd viewMenu-<view>; rows or items a page lacks are skipped (showRow, markViewMenu).
var rightPanelView = 'program';
var VIEW_MENU_ITEMS = ['off', 'program', 'shutdown', 'spam'];

function setRightPanelView(view) {
    rightPanelView = view;
    var menu = document.getElementById('viewMenu');
    if (menu) menu.style.display = 'none';
    markViewMenu();
    if (datapacket) showplayerprogram(CurrentLine);
}

function toggleViewMenu() {
    var menu = document.getElementById('viewMenu');
    var opening = menu.style.display !== 'block';
    menu.style.display = opening ? 'block' : 'none';
    if (opening) markViewMenu();
}

// Outline the menu item for the view that is showing now.
function markViewMenu() {
    VIEW_MENU_ITEMS.forEach(function (view) {
        var item = document.getElementById('viewMenu-' + view);
        if (item) item.style.outline = view === rightPanelView ? '3px solid #000000' : '';
    });
}

// Tapping a robot's status flips between the dealt hand and the Shut Down panel.
function toggleExtrasPanel() {
    setRightPanelView(rightPanelView === 'shutdown' ? 'program' : 'shutdown');
}

function showRow(id, show) {
    var row = document.getElementById(id);
    if (row) row.style.display = show ? '' : 'none';
}

// ── Show My Deck rows ──
// Fetched, not broadcast. showplayerprogram runs on every broadcast, so fetch again only when
// something that could change the rows has changed: the robot, the game state, or the robot's
// dealt/played cards.
var deckViewKey = null;

function updateDeckView(rbt) {
    var key = [rbt.RobotID, datapacket.gamestate, rbt.CardsDealt, rbt.CardsPlayed].join('|');
    if (key === deckViewKey) return;
    deckViewKey = key;

    var robotId = rbt.RobotID;
    var getJson = function (url) { return fetch(url).then(function (resp) { return resp.json(); }); };
    var body = document.getElementById('deckBody');
    // Refetches happen on every card played, so keep the old rows up until the new ones
    // arrive instead of flashing "Loading..." -- show it only when there's nothing yet.
    if (!body.rows.length) addTextRow(body, 'Loading...');
    Promise.all([getJson('/api/cards/' + robotId), getJson('/api/history/turn')])
        .then(function (results) {
            if (key !== deckViewKey) return; // a newer robot/state has been asked for since
            renderDeckView(body, results[0], results[1], robotId);
        })
        .catch(function (err) {
            if (key === deckViewKey) {
                body.innerHTML = '';
                addTextRow(body, 'Could not load the cards.');
                deckViewKey = null;
            }
            console.error(err.toString());
        });
}

// index.html only: the program panel (#showprogram) spans every player row (buildPlayerRows'
// rowspan), so the deck rows would stretch the whole player list. In Show My Deck the panel's
// contents (#programScroll) scroll as one instead -- program cards, dealt hand and deck
// together -- in a box as tall as the panel is without the deck, i.e. the height the Program
// Cards view has, so the player rows don't change. No limit in the other views.
// gmindex.html has no #programScroll, so this does nothing there.
// Measuring means hiding the deck for a moment, which resets the box's scroll position. That
// fights a scroll the player is in the middle of (it runs on every broadcast and card-image
// load), so measure again only when something the height depends on has changed: the page
// width (not height: a phone's address bar showing/hiding while scrolling changes that), the
// number of player rows, and the height of the cards above the deck -- which can be read
// without hiding anything.
var programScrollKey = null;

function fitProgramScroll() {
    var box = document.getElementById('programScroll');
    var cell = document.getElementById('showprogram');
    if (!box || !cell) return;
    var limited = rightPanelView === 'spam';
    box.classList.toggle('limited', limited); // index.html's CSS: room for a desktop scrollbar
    document.documentElement.classList.toggle('deckView', limited); // index.html's CSS: no pull-to-refresh
    if (!limited) { box.style.maxHeight = ''; programScrollKey = null; return; }
    var deck = document.getElementById('deckBody');
    var table = box.querySelector('table');
    var above = deck.getBoundingClientRect().top - table.getBoundingClientRect().top;
    var key = [window.innerWidth, document.getElementById('playerRows').rows.length, above].join('|');
    if (key === programScrollKey && box.style.maxHeight) return;
    programScrollKey = key;
    var scrollTop = box.scrollTop; // hiding the deck below resets it
    // The cell's height with the deck hidden and no limit on the box: what the player rows
    // and the cards above the deck need.
    box.style.maxHeight = '';
    deck.style.display = 'none';
    var style = getComputedStyle(cell);
    var height = cell.getBoundingClientRect().height
        - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
    deck.style.display = '';
    box.style.maxHeight = height + 'px';
    box.scrollTop = scrollTop;
}

window.addEventListener('resize', fitProgramScroll);
// The card images have no height until they load, so the cards above the deck grow as they
// arrive: fit again then. ('load' doesn't bubble, hence the capture listener.) The deck's own
// images don't change the height.
document.addEventListener('load', function (ev) {
    var img = ev.target;
    if (img.tagName === 'IMG' && img.closest('#showprogram') && !img.closest('#deckBody')) fitProgramScroll();
}, true);

// Drawn straight into the program table's deckBody <tbody>, so the cards line up in the same
// 5 columns as the program registers and dealt hand above -- but without their white cells.
var CARD_LOCATION_DECK = 0;        // MoveCardLocations
var CARD_LOCATION_DISCARD = 3;
var CARD_LOCATION_PLAYED_SPAM = 5; // spent Spam: the damage discard pile, no longer the robot's
var CARD_TYPE_SPAM = 10;           // MoveCardTypes

function addTextRow(body, text, bold) {
    var td = body.insertRow().insertCell();
    td.colSpan = 5;
    td.style.paddingTop = '6px';
    if (bold) td.style.fontWeight = 'bold';
    td.textContent = text;
}

// cards: [{cardTypeID, cardName}] -- five to a row.
function addCardRows(body, cards) {
    var tr = null;
    cards.forEach(function (c, i) {
        if (i % 5 === 0) tr = body.insertRow();
        var td = tr.insertCell();
        td.align = 'center';
        var img = document.createElement('img');
        img.src = 'images/type' + c.cardTypeID + '.png';
        img.width = 50;
        if (c.cardName) img.title = c.cardName;
        img.style.cursor = 'default'; // gmindex.html's #programPanel img makes it a pointer
        td.appendChild(img);
    });
}

// cards: /api/cards' [{location, locationName, cardTypeID, cardName}], sorted by location and
// type (never draw order). history: GetTurnHistory's {turn, robots: [{robotID, cardTypes}]}.
function renderDeckView(body, cards, history, robotId) {
    body.innerHTML = '';
    var owned = cards.filter(function (c) { return c.location !== CARD_LOCATION_PLAYED_SPAM; });
    var spam = owned.filter(function (c) { return c.cardTypeID === CARD_TYPE_SPAM; }).length;
    addTextRow(body, owned.length + ' cards, ' + spam + ' Spam', true);

    [[CARD_LOCATION_DECK, 'Deck'], [CARD_LOCATION_DISCARD, 'Discard']].forEach(function (pile) {
        var inPile = owned.filter(function (c) { return c.location === pile[0]; });
        addTextRow(body, pile[1] + ' (' + inPile.length + ')');
        addCardRows(body, inPile);
    });

    var robot = history.robots.find(function (r) { return r.robotID === robotId; });
    if (!robot) { addTextRow(body, 'Last Hand: none yet'); return; }
    addTextRow(body, 'Last Hand (Turn ' + history.turn + ')');
    addCardRows(body, robot.cardTypes.slice(0, 5).map(function (t) { return { cardTypeID: t || 0 }; }));
}

// The Shut Down button (extras panel) always toggles, as before; the server only accepts it
// while programming (GameState 4). The bottom bar -- "Shutting Down - Cancel" -- shows under
// whichever of the two views is up for as long as shut down is selected.
// Sit Out (set by the GM) shows the same way; cancelling it clears it for good -- only the GM
// can turn it back on (DataService.ToggleShutDown).
function updateShutDownButton(rbt) {
    var sitOut = rbt.ShutDown === SHUT_DOWN_SIT_OUT;
    var on = rbt.ShutDown === SHUT_DOWN_CURRENTLY || sitOut;

    var btn = document.getElementById('shutDownBtn');
    btn.textContent = sitOut ? 'Cancel Sit Out' : on ? 'Cancel Shut Down' : 'Shut Down';
    btn.style.backgroundColor = on ? '#ffff00' : '';
    btn.style.color = on ? '#000000' : '';

    var showBar = datapacket && datapacket.gamestate === 4 && on;
    document.getElementById('shutDownRow').style.display = showBar ? '' : 'none';
    document.getElementById('shutDownCancelBtn').textContent =
        (sitOut ? 'Sitting Out' : 'Shutting Down') + ' \u2014 Cancel';
}

function showall()
{
    robots = datapacket.robots
    buildPlayerRows(robots);

    //robotjson = robots;
    document.getElementById("title").innerText = datapacket.titlemsg;

    var showGmControls = IsGM && gmViewActive;
    var viewMenu = document.getElementById('viewMenu');
    document.getElementById('robotHeader').style.cursor = (showGmControls || viewMenu) ? 'pointer' : 'default';
    if (viewMenu && showGmControls) viewMenu.style.display = 'none';
    document.getElementById('statusHeader').innerText = showGmControls ? 'Connect' : 'Status';
    if (!showGmControls) {
        document.getElementById('gmMenu').style.display = 'none';
        closeGmSubmenus();
    }

    // GM mode + no game running (gamestate===25, was a separate IsRunning flag): offer to
    // pick a GameData row and start it.
    var showGmStart = showGmControls && datapacket.gamestate === 25;
    document.getElementById('gmtable').style.display = showGmStart ? '' : 'none';
    if (showGmStart && gameDataOptions === null) loadGameDataOptions();

    for(var i = 0;i<robots.length;i++)
    {
        //console.log(robots[i]);
        // Row DOM ids are array position (buildPlayerRows' "rid = i + 1"), not Priority --
        // Priority defaults to 0 for every not-yet-claimed seat during setup (GameState==1),
        // so multiple robots can share Priority 0 there and "button0" doesn't exist at all.
        var rid = i + 1;
        var btn = document.getElementById("button" + rid);
        btn.style = "background-color:#" + robots[i].RobotColor + "; color:#" + robots[i].RobotColorFG;
        btn.textContent = robots[i].RobotName + (robots[i].Computer > 0 ? ' (CPU)' : '');
        var flagsCell = document.getElementById("flags" + rid);
        flagsCell.innerText = robots[i].FlagEnergyCards;
        flagsCell.style.background = flagProgressBackground(robots[i]);

        var statusbox = document.getElementById("playerstatus" + rid);
        if (showGmControls) {
            // Robot Connection Screen's info, not gameplay status -- red/yellow/green/purple
            // per RobotStatus already encodes "not connected" as red, so no need to special-
            // case that color here (see install/todo.md Section 8).
            statusbox.innerText = robots[i].ConnectStatusDesc;
            statusbox.style.backgroundColor = "#" + robots[i].ConnectStatusColor;
            statusbox.style.cursor = 'pointer';
            statusbox.onclick = makeConnectHandler(robots[i].RobotID, robots[i].ConnectStatusID === CONNECT_STATUS_CONNECTED);
        } else {
            statusbox.innerText = robots[i].StatusToShow;
            statusbox.style.backgroundColor = "#" + robots[i].StatusColor;
            // Tapping your own robot's status (any robot's, for the GM) swaps the dealt hand and
            // the extras panel (toggleExtrasPanel).
            var canToggle = IsGM || robots[i].RobotID === LoggedInRobotID;
            statusbox.style.cursor = canToggle ? 'pointer' : 'default';
            statusbox.onclick = canToggle ? toggleExtrasPanel : null;
        }

        document.getElementById("tr" + rid).style = "";
    }

}

function canProgram()
{
    var gs = datapacket && datapacket.gamestate;
    return gs >= 2 && gs <= 4 && !isComputerSeat();
}

// A computer player programs its own robot (COMPUTER_PLAYER_DESIGN.md), so a player's phone
// gets no controls for it -- only the GM can still change it. The server does not enforce this.
function isComputerSeat() {
    if (IsGM) return false;
    var rbt = datapacket && datapacket.robots.find(function (r) { return r.RobotID === CurrentPlayer; });
    return !!(rbt && rbt.Computer > 0);
}

// A dealt card tapped on this device leaves the hand on screen straight away, before the server
// has handled it: RobotID -> { from: the CardsDealt the server last sent, dealt: the hand to show
// instead, time }. Used until a broadcast with a different CardsDealt arrives (the server has
// caught up), or after PENDING_DEALT_MS if none does (e.g. the server ignored the play).
var pendingDealt = {};
var PENDING_DEALT_MS = 3000;

function displayedDealt(rbt) {
    var pending = pendingDealt[rbt.RobotID];
    if (pending && rbt.CardsDealt === pending.from && Date.now() - pending.time < PENDING_DEALT_MS) {
        return pending.dealt;
    }
    delete pendingDealt[rbt.RobotID];
    return rbt.CardsDealt;
}

function PlayCard(cardObj)
{
    if (!canProgram()) return;

    // Read before redrawing: the redraw reuses these <img>s for the cards that shift left.
    var cardType = cardObj.cid;
    var location = cardObj.loc;

    // From the dealt hand (loc -1) with a register still free: take the card out of the hand
    // and redraw first, then tell the server. A full program is left alone -- the server
    // ignores the play then, so the card stays.
    var rbt = datapacket.robots.find(function (r) { return r.RobotID === CurrentPlayer; });
    if (rbt && location === -1 && cardType > 0) {
        // CardsPlayed has one entry per register; an empty one is "0".
        var registerFree = rbt.CardsPlayed.split(",").some(function (c) { return c === "" || c === "0"; });
        var hand = displayedDealt(rbt).split(",");
        var index = hand.indexOf(String(cardType));
        if (registerFree && index >= 0) {
            hand.splice(index, 1);
            pendingDealt[rbt.RobotID] = { from: rbt.CardsDealt, dealt: hand.join(","), time: Date.now() };
            showplayerprogram(CurrentLine);
        }
    }

    SendUpdate( 1, CurrentPlayer, cardType, location);
}

function confirmMessage()
{
    SendUpdate( 3, CurrentPlayer);
}

function SendUpdate(command, playerid=0, data1=0, data2=0)
{
    //console.log("SendUpdate:", command, playerid, data1, data2);
    fetch(`/api/player/${command}/${playerid}/${data1}/${data2}`)
        .catch(err => console.error(err.toString()));
}

// ── Setup phase (GameState==1) ────────────────────────────────────────────────
// This is where the seat cookie (LOGIN_COOKIE, above) is actually claimed: no robot has one
// yet (Robots holds StartGame's placeholder rows, all OperatorName="Seat ?", PlayerSeat 0), so
// there's nothing for applyLogin() to match against. Gating the whole normal render path
// (applyLogin/showall/showplayerprogram) out of this state, rather than trying to make it cope
// with placeholder rows, also means a phone here always sees the shared login box (#loginModal)
// rather than a stale match, until its seat cookie is set -- install/todo.md "Operator Data
// Setup". No player name is ever collected -- DataService.SelectSeat names the row "Seat N".
var mySetupSeat = null;
var setupSelectedBody = null; // RobotBodyID tapped this turn, until a start position commits it

function selectSetupBody(bodyId) {
    setupSelectedBody = bodyId;
    showSetupScreen(); // re-render so the tapped body shows as picked
}

function selectSetupPosition(startPosition) {
    if (!setupSelectedBody || !mySetupSeat) return;
    fetch('/api/setup/select/' + mySetupSeat + '/' + startPosition + '/' + setupSelectedBody)
        .catch(function (err) { console.error(err.toString()); });
}

// ── How-to-play cards (GameState==1) ─────────────────────────────────────────
// Shown while players pick robots: open below "Waiting for Seat N", folded behind a "How to
// play" button on the player's own turn so the pick buttons stay in view.
// documents/GAME_RESULTS_DESIGN.md §3. Wording follows the rules as implemented (Spam on reboot:
// CreateCommands.KillRobot; shut down: documents/Archive/SHUTDOWN_DESIGN.md).
var INSTRUCTION_CARDS = [
    { title: 'The goal', text: function (flags) {
        return 'Program your robot to touch the flags in order: ' +
            (flags > 0 ? '1, 2, 3 ... up to ' + flags : '1, 2, 3 and so on') +
            '. After the last flag, start again at flag 1 and keep going. ' +
            'The game ends when the Game Master calls it. Most flags touched wins.'; } },
    { title: 'Each turn', text: function () {
        return 'You get a hand of cards. Tap 5 of them in the order you want them to run. ' +
            'When every robot is programmed, the robots move one card at a time, in the order shown on the screen. ' +
            'The order rotates, so everyone gets to go first.'; } },
    { title: 'Your phone', text: function () {
        return 'Hold your phone lined up with the board. Arrows are from your robot\'s point of view. ' +
            'If the screen goes to sleep, pull down to refresh.'; } },
    { title: 'The board', text: function () {
        return 'Conveyor belts carry robots along: single belts 1 square, double belts 2. ' +
            'Gears turn robots. Pits, and driving off the edge of the board, take your robot out.'; } },
    { title: 'Lasers & Spam', text: function () {
        return 'Robots fire their lasers forward after each card. Every hit gives you a Spam card. ' +
            'When a Spam card comes up in your program, a random card from your deck runs instead.'; } },
    { title: 'Reboot', text: function () {
        return 'If your robot falls in a pit or off the board, it comes back on the reboot square ' +
            'and you get 2 Spam cards.'; } },
    { title: 'Shut down', text: function () {
        return 'Too much Spam? Tap Shut Down while programming. Your robot sits out that turn and all its ' +
            'Spam is thrown away. It can still be shot and pushed, but it does not fire.'; } },
];
var instructionCard = 0;          // card showing; kept across re-renders
var instructionsOpenOnTurn = false; // "How to play" opened during the player's own pick

function renderInstructionCard() {
    var card = INSTRUCTION_CARDS[instructionCard];
    var flags = datapacket && datapacket.totalflags ? datapacket.totalflags : 0;
    var last = INSTRUCTION_CARDS.length - 1;
    var nav = 'width:auto; min-width:80px; display:inline-block; margin:0;';
    return '<div style="background-color:#ffffff; border:1px solid #a0a0a0; border-radius:6px; padding:10px; margin-top:10px; max-width:420px;">' +
        '<div style="display:flex; justify-content:space-between; color:#606060; font-size:14px;">' +
        '<span>How to play</span><span>' + (instructionCard + 1) + ' / ' + INSTRUCTION_CARDS.length + '</span></div>' +
        '<h3 style="margin:6px 0;">' + card.title + '</h3>' +
        '<p style="font-size:18px; line-height:1.35; margin:0 0 10px 0;">' + card.text(flags) + '</p>' +
        '<div style="display:flex; justify-content:space-between;">' +
        '<button class="button" style="' + nav + (instructionCard === 0 ? ' visibility:hidden;' : '') +
            '" onclick="stepInstructionCard(-1);">Back</button>' +
        '<button class="button" style="' + nav + (instructionCard === last ? ' visibility:hidden;' : '') +
            '" onclick="stepInstructionCard(1);">Next</button>' +
        '</div></div>';
}

function stepInstructionCard(step) {
    instructionCard = Math.max(0, Math.min(INSTRUCTION_CARDS.length - 1, instructionCard + step));
    if (instructionsModalOpen()) document.getElementById('instructionsContent').innerHTML = renderInstructionCard();
    else showSetupScreen();
}

// index.html's ☰ menu > How to Play: the same cards in a pop-up, any time during the game.
function instructionsModalOpen() {
    var modal = document.getElementById('instructionsModal');
    return !!modal && modal.style.display === 'block';
}

function openInstructions() {
    var menu = document.getElementById('viewMenu');
    if (menu) menu.style.display = 'none';
    document.getElementById('instructionsContent').innerHTML = renderInstructionCard();
    document.getElementById('instructionsModal').style.display = 'block';
}

function closeInstructions() {
    document.getElementById('instructionsModal').style.display = 'none';
}

function toggleInstructionsOnTurn() {
    instructionsOpenOnTurn = !instructionsOpenOnTurn;
    showSetupScreen();
}

function renderSetupStatus(seat, config) {
    var htmlseat = '<p>You are Seat ' + seat + '.</p>';
    if (config.PlayerToSelect !== seat) {
        html = htmlseat + '<p>Waiting for Seat ' + config.PlayerToSelect + ' to finish choosing...</p>' +
            renderInstructionCard();
        document.getElementById('setupContent').innerHTML = html;
        return;
    }

    // Instructions in the first column, each beside the list it refers to.
    html = '<table style="border-collapse:collapse;">';

    html += '<tr><td style="vertical-align:top; padding:4px 8px 4px 0;">';
    html += htmlseat + '<b>Your turn!</b><br><br>Pick a robot and<br>starting position:</td><td style="width:200px;">';
    for (var i = 0; i < config.AvailableRobots.length; i++) {
        var b = config.AvailableRobots[i];
        var picked = setupSelectedBody === b.RobotBodyID;
        html += "<button class='button' style='margin:1px; background-color:#" + b.Color + "; color:#" + b.ColorFG +
            (picked ? "; border:3px solid #000000;" : "") +
            "' onclick='selectSetupBody(" + b.RobotBodyID + ");'>" + b.Name + "</button>";
    }
    html += '</td>';

    html += '<td style="vertical-align:top;width:200px;">';
    for (var i = 0; i < config.AvailableStartPositions.length; i++) {
        var pos = config.AvailableStartPositions[i];
        html += "<button class='button' style='margin:1px;' onclick='selectSetupPosition(" + pos + ");'>Start " + pos + "</button>";
    }
    html += '</td></tr>';

    html += '</table>';
    html += '<button class="button" style="width:auto; margin-top:10px; padding:4px 14px;" onclick="toggleInstructionsOnTurn();">' +
        (instructionsOpenOnTurn ? 'Hide how to play' : 'How to play') + '</button>';
    if (instructionsOpenOnTurn) html += renderInstructionCard();
    document.getElementById('setupContent').innerHTML = html;
}

// Only ever called for a non-GM cookie -- both call sites (the datapacket listener and
// refreshAfterLogin()) route the GM straight to the normal main screen instead, since GM
// doesn't take a seat.
function showSetupScreen() {
    document.getElementById('setupScreen').style.display = '';
    document.getElementById('mainTable').style.display = 'none';

    var cookieVal = getCookie(LOGIN_COOKIE);
    mySetupSeat = cookieVal !== null ? parseInt(cookieVal, 10) : null;
    // Only a missing/unparseable cookie forces a re-login. A seat number is never invalidated
    // by how many placeholder robots *this* game happens to have -- a new game's robot count
    // depends on the board's own PlayerStart squares (StartGame()) and can differ from the last
    // game's, so comparing against it here was rejecting perfectly good returning-phone cookies
    // and re-showing the login box on every new game. If this game genuinely has no room for
    // the seat, PlayerToSelect below simply never reaches it and the player sees "waiting"
    // instead -- no reason to also make them retype their seat number.
    if (!mySetupSeat || mySetupSeat < 1) {
        showLogin();
        return;
    }
    hideLogin();

    var config = datapacket.GameConfig || { PlayerToSelect: 0, AvailableRobots: [], AvailableStartPositions: [] };
    renderSetupStatus(mySetupSeat, config);
}

function hideSetupScreen() {
    var setupEl = document.getElementById('setupScreen');
    if (setupEl) setupEl.style.display = 'none';
    document.getElementById('mainTable').style.display = '';
    setupSelectedBody = null; // reset for next time GameState==1 comes around (a new game)
}

// ── Game results (after End Game) ───────────────────────────────────────────
// Shared by gmindex.html (full Results view) and index.html (ranking below).
// documents/GAME_RESULTS_DESIGN.md.

// callback(data, null) on success, callback(null, message) on failure.
function fetchGameResults(callback) {
    fetch('/api/results')
        .then(function (r) { if (!r.ok) throw new Error('HTTP ' + r.status); return r.json(); })
        .then(function (data) { callback(data, null); })
        .catch(function (err) { callback(null, err.message); });
}

function resultsEscape(text) {
    return String(text).replace(/[&<>"']/g, function (c) {
        return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
}

// 75.4 -> "1:15"
function formatSeconds(seconds) {
    var s = Math.round(seconds);
    var m = Math.floor(s / 60);
    s = s % 60;
    return m + ':' + (s < 10 ? '0' : '') + s;
}

// Phones (index.html only -- it has #resultsScreen). Fetched once each time the game stops;
// null while a game runs.
var phoneResults = null;

// True when the ranking is showing (it replaces the player table, like the setup screen).
function showPhoneResults() {
    var screen = document.getElementById('resultsScreen');
    if (!screen) return false;
    if (phoneResults === null) {
        phoneResults = { loading: true };
        fetchGameResults(function (data) {
            phoneResults = data || { played: false };
            // Still stopped and not the GM: show it now rather than at the next broadcast.
            if (phoneResults.played && datapacket && datapacket.gamestate === 25 && !isGmCookie()) showPhoneResults();
        });
    }
    if (!phoneResults.played) return false;

    screen.style.display = '';
    document.getElementById('mainTable').style.display = 'none';

    var seatCookie = getCookie(LOGIN_COOKIE);
    var mySeat = seatCookie !== null ? parseInt(seatCookie, 10) : null;
    var me = phoneResults.robots.find(function (r) { return r.seat === mySeat; });

    // Stat columns, dropped from the right (fitPhoneResults) if the table would be wider than the
    // screen; the cells never wrap.
    var cols = [
        { head: 'Flags',  value: function (r) { return '<b>' + r.flags + '</b>'; } },
        { head: 'Deaths', value: function (r) { return r.deaths; } },
        { head: 'Spam',   value: function (r) { return r.spam; } },
        { head: 'Hits',   value: function (r) { return r.damageDealt; } },
        { head: 'Push/ed', value: function (r) { return r.pushesGiven + '/' + r.pushedBy; } },
    ];
    var cell = 'padding:6px 3px; white-space:nowrap; text-align:center;';

    var html = '<h3 style="margin-top:0;">Game over</h3>' +
        '<table id="phoneResultsTable" style="border-collapse:collapse; font-size:18px; background-color:#ffffff;">' +
        '<tr style="color:#606060; font-size:14px;"><td style="' + cell + '">#</td><td style="padding:6px 4px;">Robot</td>' +
        cols.map(function (c, i) { return '<td class="rCol' + i + '" style="' + cell + '">' + c.head + '</td>'; }).join('') + '</tr>';
    phoneResults.robots.forEach(function (r) {
        var mine = me && r.robotID === me.robotID;
        html += '<tr style="border-bottom:1px solid #e0e0e0;' + (mine ? ' outline:3px solid #000000;' : '') + '">' +
            '<td style="' + cell + '"><b>' + r.place + '</b></td>' +
            '<td style="padding:6px 3px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; max-width:9em;' +
            ' background-color:#' + r.color + '; color:#' + r.colorFG + '; font-weight:bold;">' +
            resultsEscape(r.name) + (mine ? ' (you)' : '') + '</td>' +
            cols.map(function (c, i) { return '<td class="rCol' + i + '" style="' + cell + '">' + c.value(r) + '</td>'; }).join('') +
            '</tr>';
    });
    html += '</table>';
    if (me && me.computer === 0 && me.avgSecondsBehindFirst !== null) {
        html += '<p style="color:#404040;">You programmed on average ' + formatSeconds(me.avgSecondsBehindFirst) +
            ' after the first player.</p>';
    }
    html += '<p style="color:#606060; font-size:14px;">' + phoneResults.turnsPlayed + ' turns played.</p>';
    document.getElementById('resultsContent').innerHTML = html;
    fitPhoneResults(cols.length);
    return true;
}

// Hides stat columns from the right until the ranking fits the screen without scrolling.
function fitPhoneResults(columnCount) {
    var table = document.getElementById('phoneResultsTable');
    var box = document.getElementById('resultsContent');
    for (var i = columnCount - 1; i >= 0 && table.offsetWidth > box.clientWidth; i--) {
        table.querySelectorAll('.rCol' + i).forEach(function (td) { td.style.display = 'none'; });
    }
}

function hidePhoneResults() {
    var screen = document.getElementById('resultsScreen');
    if (screen) screen.style.display = 'none';
}

// connection/reconnect handling lives in js/datahub-connection.js; this listens for
// the payload it dispatches.
document.addEventListener('datapacket', function (ev) {
    datapacket = ev.detail;

    // GM doesn't claim a seat, so skip the seat-claim screen for them during setup and just
    // show the normal main screen (robot list, connect status, GM menu), same as any other
    // game state.
    if (datapacket.gamestate === 1 && !isGmCookie()) {
        showSetupScreen();
        return;
    }
    hideSetupScreen();

    // After End Game players see the ranking; the GM keeps the normal screen (its menu starts
    // the next game). gmindex.html has no #resultsScreen, so this is a no-op there.
    if (datapacket.gamestate !== 25) phoneResults = null;
    else if (!isGmCookie() && showPhoneResults()) return;
    hidePhoneResults();

    applyLogin();
    showall();
    showplayerprogram(CurrentLine);
});


// Progress bar for the F/E/C cell (index.html and gmindex.html): shade it left to right by
// flags touched out of the board's total.
function flagProgressBackground(robot) {
    var flagPct = datapacket && datapacket.totalflags > 0
        ? Math.max(0, Math.min(100, Math.round(100 * robot.CurrentFlag / datapacket.totalflags)))
        : 0;
    return flagPct > 0
        ? "linear-gradient(to right, #8fd18f " + flagPct + "%, #e0e0e0 " + flagPct + "%)"
        : "#e0e0e0";
}
