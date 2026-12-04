export interface ServerConfig {
  runtime: string;
  serverName: string;
  romVersion: string;
  dataVersion: string;
  eventIds: number[];
  apiToken?: string;
  accessKey?: string;
}

export interface UserMusicDetail {
  musicId: number;
  level: number;
  playCount: number;
  achievement: number;
  comboStatus: number;
  syncStatus: number;
  deluxscoreMax: number;
  scoreRank: number;
  extNum1: number;
}

export interface StoredUserProfile {
  userId: number;
  accessCode: string;
  isNew: boolean;
  loginCount: number;
  consecutiveLoginCount: number;
  lastLoginDate: string;
  detail: Record<string, unknown>;
  extend: Record<string, unknown>;
  option: Record<string, unknown>;
  rating: Record<string, unknown>;
  activity: { playList: unknown[]; musicList: unknown[] };
  characters: Record<string, unknown>[];
  maps: Record<string, unknown>[];
  items: Record<string, unknown>[];
  favorites: Record<string, unknown>[];
  favoriteItems: Record<string, unknown>[];
  courses: Record<string, unknown>[];
  charges: Record<string, unknown>[];
  loginBonuses: Record<string, unknown>[];
  intimate: Record<string, unknown>[];
  shopStock: Record<string, unknown>[];
  ghosts: Record<string, unknown>[];
  regions: Record<string, unknown>[];
}

export function formatJstDate(date = new Date()): string {
  const jst = new Date(date.getTime() + 9 * 3600 * 1000);
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${jst.getUTCFullYear()}-${pad(jst.getUTCMonth() + 1)}-${pad(jst.getUTCDate())} ${pad(jst.getUTCHours())}:${pad(jst.getUTCMinutes())}:${pad(jst.getUTCSeconds())}`;
}

export function defaultUserDetail(userId: number, accessCode: string, nickname: string, cfg: ServerConfig): Record<string, unknown> {
  const now = formatJstDate();
  return {
    accessCode,
    userName: nickname || "SINMAI",
    isNetMember: 1,
    point: 0,
    totalPoint: 0,
    iconId: 1,
    plateId: 1,
    titleId: 1,
    partnerId: 1,
    frameId: 1,
    selectMapId: 1,
    totalAwake: 0,
    gradeRating: 0,
    musicRating: 0,
    playerRating: 0,
    highestRating: 0,
    gradeRank: 0,
    classRank: 0,
    courseRank: 0,
    charaSlot: [101, 0, 0, 0, 0],
    charaLockSlot: [0, 0, 0, 0, 0],
    contentBit: 0,
    playCount: 0,
    currentPlayCount: 0,
    renameCredit: 0,
    mapStock: 0,
    eventWatchedDate: "2020-01-01 00:00:00",
    lastGameId: "SDEZ",
    lastRomVersion: cfg.romVersion,
    lastDataVersion: cfg.dataVersion,
    lastLoginDate: now,
    lastPlayDate: now,
    lastPlayCredit: 1,
    lastPlayMode: 0,
    lastPlaceId: 1,
    lastPlaceName: cfg.serverName,
    lastAllNetId: 0,
    lastRegionId: 1,
    lastRegionName: "TOKYO",
    lastClientId: "A63E01A0000",
    lastCountryCode: "JPN",
    lastSelectEMoney: 0,
    lastSelectTicket: 0,
    lastSelectCourse: 0,
    lastCountCourse: 0,
    firstGameId: "SDEZ",
    firstRomVersion: cfg.romVersion,
    firstDataVersion: cfg.dataVersion,
    firstPlayDate: now,
    compatibleCmVersion: cfg.romVersion,
    dailyBonusDate: "2020-01-01 00:00:00",
    dailyCourseBonusDate: "2020-01-01 00:00:00",
    lastPairLoginDate: "2020-01-01 00:00:00",
    lastTrialPlayDate: "2020-01-01 00:00:00",
    playVsCount: 0,
    playSyncCount: 0,
    winCount: 0,
    helpCount: 0,
    comboCount: 0,
    totalDeluxscore: 0,
    totalBasicDeluxscore: 0,
    totalAdvancedDeluxscore: 0,
    totalExpertDeluxscore: 0,
    totalMasterDeluxscore: 0,
    totalReMasterDeluxscore: 0,
    totalSync: 0,
    totalBasicSync: 0,
    totalAdvancedSync: 0,
    totalExpertSync: 0,
    totalMasterSync: 0,
    totalReMasterSync: 0,
    totalAchievement: 0,
    totalBasicAchievement: 0,
    totalAdvancedAchievement: 0,
    totalExpertAchievement: 0,
    totalMasterAchievement: 0,
    totalReMasterAchievement: 0,
    playerOldRating: 0,
    playerNewRating: 0,
    banState: 0,
    friendRegistSkip: 0,
    dateTime: Math.floor(Date.now() / 1000),
  };
}

export function defaultUserExtend(): Record<string, unknown> {
  return {
    selectMusicId: 0,
    selectDifficultyId: 0,
    categoryIndex: 0,
    musicIndex: 0,
    extraFlag: 0,
    selectScoreType: 1,
    extendContentBit: 0,
    isPhotoAgree: false,
    isGotoCodeRead: false,
    selectResultDetails: false,
    selectResultScoreViewType: 0,
    sortCategorySetting: 0,
    sortMusicSetting: 0,
    playStatusSetting: 0,
    selectedCardList: [0, 0, 0, 0],
    encountMapNpcList: [],
  };
}

export function defaultUserOption(): Record<string, unknown> {
  return {
    optionKind: 0,
    noteSpeed: 14,
    slideSpeed: 10,
    touchSpeed: 14,
    tapDesign: 0,
    holdDesign: 0,
    slideDesign: 0,
    starType: 0,
    outlineDesign: 0,
    noteSize: 1,
    slideSize: 1,
    touchSize: 1,
    starRotate: 1,
    dispCenter: 0,
    outFrameType: 0,
    dispChain: 0,
    dispRate: 0,
    dispBar: 0,
    touchEffect: 2,
    submonitorAnimation: 0,
    submonitorAchive: 0,
    submonitorAppeal: 0,
    matching: 1,
    trackSkip: 0,
    brightness: 1,
    mirrorMode: 0,
    dispJudge: 0,
    dispJudgePos: 2,
    dispJudgeTouchPos: 1,
    adjustTiming: 20,
    judgeTiming: 20,
    ansVolume: 6,
    tapHoldVolume: 5,
    criticalSe: 0,
    tapSe: 0,
    breakSe: 0,
    breakVolume: 5,
    exSe: 0,
    exVolume: 5,
    slideSe: 0,
    slideVolume: 5,
    breakSlideVolume: 5,
    touchVolume: 5,
    touchHoldVolume: 5,
    damageSeVolume: 5,
    headPhoneVolume: 0,
    sortTab: 0,
    sortMusic: 0,
  };
}

export function defaultUserRating(): Record<string, unknown> {
  return {
    rating: 0,
    ratingList: [],
    newRatingList: [],
    nextRatingList: [],
    nextNewRatingList: [],
    udemae: {
      rate: 0,
      maxRate: 0,
      classValue: 0,
      maxClassValue: 0,
      totalWinNum: 0,
      totalLoseNum: 0,
      maxWinNum: 0,
      maxLoseNum: 0,
      winNum: 0,
      loseNum: 0,
      npcTotalWinNum: 0,
      npcTotalLoseNum: 0,
      npcMaxWinNum: 0,
      npcMaxLoseNum: 0,
      npcWinNum: 0,
      npcLoseNum: 0,
    },
  };
}

export function createInitialUserProfile(
  userId: number,
  accessCode: string,
  nickname: string,
  cfg: ServerConfig,
): StoredUserProfile {
  return {
    userId,
    accessCode,
    isNew: true,
    loginCount: 0,
    consecutiveLoginCount: 0,
    lastLoginDate: formatJstDate(),
    detail: defaultUserDetail(userId, accessCode, nickname, cfg),
    extend: defaultUserExtend(),
    option: defaultUserOption(),
    rating: defaultUserRating(),
    activity: { playList: [], musicList: [] },
    characters: [{ characterId: 101, level: 1, awakening: 0, useCount: 0 }],
    maps: [{ mapId: 1, distance: 0, isLock: false, isClear: false, isComplete: false }],
    items: [
      { itemKind: 1, itemId: 1, stock: 1, isValid: true },
      { itemKind: 2, itemId: 1, stock: 1, isValid: true },
      { itemKind: 3, itemId: 1, stock: 1, isValid: true },
      { itemKind: 10, itemId: 1, stock: 1, isValid: true },
      { itemKind: 11, itemId: 1, stock: 1, isValid: true },
    ],
    favorites: [],
    favoriteItems: [],
    courses: [],
    charges: [],
    loginBonuses: [],
    intimate: [],
    shopStock: [],
    ghosts: [],
    regions: [],
  };
}

export function defaultGameSetting(): Record<string, unknown> {
  return {
    isMaintenance: false,
    requestInterval: 10,
    rebootStartTime: "2020-01-01 00:00:00",
    rebootEndTime: "2020-01-01 00:00:00",
    movieUploadLimit: 0,
    movieStatus: 0,
    movieServerUri: "",
    deliverServerUri: "",
    oldServerUri: "",
    usbDlServerUri: "",
    rebootInterval: 0,
  };
}
