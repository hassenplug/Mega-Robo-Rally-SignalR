-- 2026-12-09: CurrentGameData setting for the last player's Save button.
-- LastPlayerSave = 1: once every other human robot is Ready, the last human's phone shows a
-- Save button in dealt-card slot 10, and the turn does not lock in (GameState 4 -> 5) until it
-- is pressed (or the GM presses Next State). 0 = off (the turn locks in as soon as everyone is
-- Ready, as before). A missing row also reads as off.
-- The press itself is recorded in the existing, previously unused ProgramsReady row (iKey 11).
INSERT IGNORE INTO `CurrentGameData` (`sKey`, `iValue`, `sValue`, `Category`, `iKey`)
VALUES ('LastPlayerSave', 0, NULL, 'Toggle', 29);

-- To turn it on:  UPDATE CurrentGameData SET iValue = 1 WHERE sKey = 'LastPlayerSave';
