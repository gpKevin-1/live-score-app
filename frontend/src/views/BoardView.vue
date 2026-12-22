<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useRoute } from 'vue-router'
import * as signalR from '@microsoft/signalr'

const route = useRoute()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const STORAGE_COURT_COUNT_KEY = 'manager_court_count_v1'

const chineseNumbers = ['一', '二', '三', '四', '五', '六', '七', '八']

const resolveCourtCount = () => {
      const queryCount = Number(route.query.courts)
      if (queryCount >= 1 && queryCount <= 8) {
        localStorage.setItem(STORAGE_COURT_COUNT_KEY, String(queryCount))
        return queryCount
      }
      const savedCount = Number(localStorage.getItem(STORAGE_COURT_COUNT_KEY))
      if (savedCount >= 1 && savedCount <= 8) {
        return savedCount
      }
      return 3
}

const totalCourts = ref(resolveCourtCount())

const courtOptions = computed(() => {
      return Array.from({ length: totalCourts.value }, (_, idx) => {
        const num = idx + 1
        return {
          value: `court_${num}`,
          label: `第${chineseNumbers[idx] || num}場地 (Court ${num})`
        }
      })
})

const selectedCourtId = ref('court_1')
const currentMatchId = ref('')
const eventCategory = ref('男子單打')
const roundName = ref('預賽 / 小組賽')
const refereeName = ref('')
const isSwapped = ref(false)

const teamAName = ref('載入中...')
const teamBName = ref('載入中...')
const scoreA = ref(0)
const scoreB = ref(0)
const setA = ref(0)
const setB = ref(0)
const currentSet = ref(1)
const server = ref('A')
const matchStatus = ref('準備中')
const elapsedSeconds = ref(0)

// 全螢幕模式狀態
const stageRef = ref(null)
const isFullscreen = ref(false)
const fullscreenNotice = ref('')

const syncFullscreenState = () => {
      const fsEl =
        document.fullscreenElement ||
        document.webkitFullscreenElement ||
        document.mozFullScreenElement ||
        document.msFullscreenElement
      isFullscreen.value = Boolean(fsEl)
      if (isFullscreen.value) {
        fullscreenNotice.value = ''
      }
}

const toggleFullscreen = async () => {
      fullscreenNotice.value = ''
      try {
        if (!isFullscreen.value) {
          const target = stageRef.value || document.documentElement
          const reqFs =
            target.requestFullscreen ||
            target.webkitRequestFullscreen ||
            target.mozRequestFullScreen ||
            target.msRequestFullscreen
          if (!reqFs) {
            fullscreenNotice.value = '目前瀏覽器不支援全螢幕 API'
            return
          }
          await reqFs.call(target)
        } else {
          const exitFs =
            document.exitFullscreen ||
            document.webkitExitFullscreen ||
            document.mozCancelFullScreen ||
            document.msExitFullscreen
          if (exitFs) {
            await exitFs.call(document)
          }
        }
      } catch (err) {
        console.warn('切換全螢幕失敗: ', err)
        fullscreenNotice.value = '無法切換全螢幕（可能受瀏覽器限制）'
      }
}

let connection = null
let requestSeq = 0

const matchTitleDisplay = computed(() => {
      const cat = String(eventCategory.value || '').trim()
      const rd = String(roundName.value || '').trim()
      if (cat && rd) return `${cat} · ${rd}`
      return cat || rd || '賽事進行中'
})

// 依 isSwapped 決定左邊與右邊顯示哪一隊（名稱、分數、發球權同步交換）
const leftBoardTeam = computed(() => {
      if (isSwapped.value) {
        return {
          code: 'B',
          name: teamBName.value,
          score: scoreB.value,
          isServing: server.value === 'B'
        }
      }
      return {
        code: 'A',
        name: teamAName.value,
        score: scoreA.value,
        isServing: server.value === 'A'
      }
})

const rightBoardTeam = computed(() => {
      if (isSwapped.value) {
        return {
          code: 'A',
          name: teamAName.value,
          score: scoreA.value,
          isServing: server.value === 'A'
        }
      }
      return {
        code: 'B',
        name: teamBName.value,
        score: scoreB.value,
        isServing: server.value === 'B'
      }
})

const formatTime = (totalSeconds) => {
      const safeSec = Math.max(0, Number(totalSeconds) || 0)
      const mins = Math.floor(safeSec / 60)
      const secs = safeSec % 60
      return `${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`
}

const applyCourtState = (state) => {
      if (!state) return

      const rawMatchId = state.matchId ?? state.MatchId
      if (rawMatchId !== undefined) {
        currentMatchId.value = rawMatchId || ''
      }

      const rawCategory = state.eventCategory ?? state.EventCategory
      if (typeof rawCategory === 'string' && rawCategory.trim() !== '') {
        eventCategory.value = rawCategory.trim()
      }

      const rawRound = state.round ?? state.Round
      if (typeof rawRound === 'string' && rawRound.trim() !== '') {
        roundName.value = rawRound.trim()
      }

      const rawReferee = state.refereeName ?? state.RefereeName
      if (typeof rawReferee === 'string') {
        refereeName.value = rawReferee.trim()
      }

      const rawSwapped = state.isSwapped ?? state.IsSwapped
      if (typeof rawSwapped === 'boolean') {
        isSwapped.value = rawSwapped
      }

      scoreA.value = state.teamAScore ?? state.TeamAScore ?? 0
      scoreB.value = state.teamBScore ?? state.TeamBScore ?? 0
      setA.value = state.setA ?? state.SetA ?? 0
      setB.value = state.setB ?? state.SetB ?? 0
      currentSet.value = state.currentSet ?? state.CurrentSet ?? 1
      server.value = state.server ?? state.Server ?? 'A'

      const rawTeamA = state.teamAName ?? state.TeamAName
      if (typeof rawTeamA === 'string' && rawTeamA.trim() !== '') {
        teamAName.value = rawTeamA.trim()
      } else if (!currentMatchId.value) {
        teamAName.value = '等待指派隊伍 A'
      }

      const rawTeamB = state.teamBName ?? state.TeamBName
      if (typeof rawTeamB === 'string' && rawTeamB.trim() !== '') {
        teamBName.value = rawTeamB.trim()
      } else if (!currentMatchId.value) {
        teamBName.value = '等待指派隊伍 B'
      }

      matchStatus.value = state.status ?? state.Status ?? '準備中'
      elapsedSeconds.value = state.elapsedSeconds ?? state.ElapsedSeconds ?? 0
}

const fetchBoardState = async (courtId) => {
      if (!connection || connection.state !== signalR.HubConnectionState.Connected) return
      const seq = ++requestSeq
      try {
        const state = await connection.invoke('GetCourtInfo', courtId)
        if (seq !== requestSeq || courtId !== selectedCourtId.value) return
        applyCourtState(state)
      } catch (err) {
        console.error('看板端取得場地資訊失敗: ', err)
      }
}

const switchBoardCourt = async (newCourtId) => {
      if (!newCourtId) return
      const prevCourtId = selectedCourtId.value
      selectedCourtId.value = newCourtId
      const seq = ++requestSeq

      teamAName.value = '載入中...'
      teamBName.value = '載入中...'
      scoreA.value = 0
      scoreB.value = 0
      setA.value = 0
      setB.value = 0
      currentSet.value = 1
      isSwapped.value = false
      refereeName.value = ''
      matchStatus.value = '準備中'
      elapsedSeconds.value = 0

      if (connection && connection.state === signalR.HubConnectionState.Connected) {
        try {
          if (prevCourtId && prevCourtId !== newCourtId) {
            await connection.invoke('LeaveCourt', prevCourtId)
          }
          await connection.invoke('JoinCourt', newCourtId)
          if (seq === requestSeq) {
            await fetchBoardState(newCourtId)
          }
        } catch (err) {
          console.error('切換場地失敗: ', err)
        }
      }
}

const handleStorageSync = async (e) => {
      if (e.key === STORAGE_COURT_COUNT_KEY && !route.query.courts) {
        totalCourts.value = resolveCourtCount()
        const isStillValid = courtOptions.value.some((opt) => opt.value === selectedCourtId.value)
        if (!isStillValid) {
          await switchBoardCourt('court_1')
        }
      }
}

onMounted(async () => {
      totalCourts.value = resolveCourtCount()

      if (route.query.court) {
        const requestedCourt = String(route.query.court)
        const isValidCourt = courtOptions.value.some((opt) => opt.value === requestedCourt)
        selectedCourtId.value = isValidCourt ? requestedCourt : 'court_1'
      }

      window.addEventListener('storage', handleStorageSync)
      document.addEventListener('fullscreenchange', syncFullscreenState)
      document.addEventListener('webkitfullscreenchange', syncFullscreenState)
      document.addEventListener('mozfullscreenchange', syncFullscreenState)
      document.addEventListener('MSFullscreenChange', syncFullscreenState)
      syncFullscreenState()

      connection = new signalR.HubConnectionBuilder()
        .withUrl(hubUrl)
        .withAutomaticReconnect()
        .build()

      connection.on('ReceiveScoreUpdate', (state) => {
        const recvCourtId = state?.courtId ?? state?.CourtId
        if (state && recvCourtId === selectedCourtId.value) {
          applyCourtState(state)
        }
      })

      connection.onreconnected(async () => {
        try {
          await connection.invoke('JoinCourt', selectedCourtId.value)
          await fetchBoardState(selectedCourtId.value)
        } catch (err) {
          console.error('重新連線後同步場地狀態失敗: ', err)
        }
      })

      try {
        await connection.start()
        await connection.invoke('JoinCourt', selectedCourtId.value)
        await fetchBoardState(selectedCourtId.value)
      } catch (err) {
        console.error('連線失敗: ', err)
      }
})

onUnmounted(async () => {
      window.removeEventListener('storage', handleStorageSync)
      document.removeEventListener('fullscreenchange', syncFullscreenState)
      document.removeEventListener('webkitfullscreenchange', syncFullscreenState)
      document.removeEventListener('mozfullscreenchange', syncFullscreenState)
      document.removeEventListener('MSFullscreenChange', syncFullscreenState)
      if (connection) {
        try {
          if (connection.state === signalR.HubConnectionState.Connected) {
            await connection.invoke('LeaveCourt', selectedCourtId.value)
          }
          await connection.stop()
        } catch (err) {
          console.warn('關閉 SignalR 連線時發生錯誤: ', err)
        }
      }
})
</script>

<template>
    <div ref="stageRef" class="px-stage" :class="{ 'is-fullscreen': isFullscreen }">
        <div class="px-poly-bg" aria-hidden="true"></div>

        <div class="px-board">
            <button type="button"
                    class="fullscreen-btn"
                    :class="{ active: isFullscreen }"
                    :title="isFullscreen ? '退出全螢幕 (ESC)' : '進入全螢幕模式'"
                    @click="toggleFullscreen">
                <span>⛶</span>
                <span>{{ isFullscreen ? 'EXIT FULL' : 'FULLSCREEN' }}</span>
            </button>

            <p v-if="fullscreenNotice" class="fullscreen-notice">{{ fullscreenNotice }}</p>

            <header class="header">
                <div class="live-eyebrow">
                    <span class="pulse-dot" :class="matchStatus"></span>
                    <span>LIVE SCOREBOARD</span>
                </div>
                <h1 class="main-title">現場即時比分大看板</h1>
                <div class="event-banner">{{ matchTitleDisplay }}</div>

                <div class="court-selector">
                    <label for="board-court-select" class="selector-label">觀看場地</label>
                    <select id="board-court-select"
                            v-model="selectedCourtId"
                            @change="switchBoardCourt(selectedCourtId)"
                            class="select-board">
                        <option v-for="opt in courtOptions" :key="opt.value" :value="opt.value">
                            {{ opt.label }}
                        </option>
                    </select>
                    <span v-if="currentMatchId" class="match-tag">#{{ currentMatchId }}</span>
                    <span v-if="isSwapped" class="swap-pill">⇄ 已換邊</span>
                </div>

                <div class="board-status-bar">
                    <span class="status-pill" :class="matchStatus">
                        {{
              matchStatus === '進行中'
                ? '■ 實況進行中'
                : matchStatus === '中場暫停'
                  ? '⏸ 中場暫停'
                  : matchStatus === '已結束'
                    ? '🏁 比賽已結束'
                    : '⏳ 賽事準備中'
                        }}
                    </span>
                    <span class="set-indicator">
                        第 {{ currentSet }} 局 · SET <strong>{{ setA }} : {{ setB }}</strong>
                    </span>
                    <span class="referee-badge">裁判：{{ refereeName || '未設定' }}</span>
                    <span class="board-timer">TIME {{ formatTime(elapsedSeconds) }}</span>
                </div>
            </header>

            <main class="scoreboard">
                <section class="px-panel team-card"
                         :class="{ serving: leftBoardTeam.isServing && matchStatus === '進行中' }">
                    <div class="card-top-row">
                        <span class="side-badge" :class="leftBoardTeam.code.toLowerCase()">
                            LEFT · {{ leftBoardTeam.code }} 區
                        </span>
                        <span v-if="leftBoardTeam.isServing && matchStatus === '進行中'" class="server-tag">
                            ★ SERVE
                        </span>
                    </div>
                    <h2 class="team-name" :title="leftBoardTeam.name">{{ leftBoardTeam.name }}</h2>
                    <div class="score-frame">
                        <div class="score-box">{{ leftBoardTeam.score }}</div>
                    </div>
                </section>

                <div class="vs-divider" aria-hidden="true">
                    <span class="vs-text">VS</span>
                </div>

                <section class="px-panel team-card"
                         :class="{ serving: rightBoardTeam.isServing && matchStatus === '進行中' }">
                    <div class="card-top-row">
                        <span class="side-badge" :class="rightBoardTeam.code.toLowerCase()">
                            RIGHT · {{ rightBoardTeam.code }} 區
                        </span>
                        <span v-if="rightBoardTeam.isServing && matchStatus === '進行中'" class="server-tag">
                            ★ SERVE
                        </span>
                    </div>
                    <h2 class="team-name" :title="rightBoardTeam.name">{{ rightBoardTeam.name }}</h2>
                    <div class="score-frame">
                        <div class="score-box">{{ rightBoardTeam.score }}</div>
                    </div>
                </section>
            </main>
        </div>
    </div>
</template>

<style scoped>
    .px-stage {
        position: relative;
        min-height: 100vh;
        padding: 24px 16px;
        box-sizing: border-box;
        background-color: #0b1120;
        background-image: linear-gradient(rgba(148, 163, 184, 0.08) 1px, transparent 1px), linear-gradient(90deg, rgba(148, 163, 184, 0.08) 1px, transparent 1px);
        background-size: 16px 16px;
        display: flex;
        align-items: center;
        justify-content: center;
        font-family: ui-monospace, 'Cascadia Mono', 'Segoe UI', system-ui, sans-serif;
        color: #f8fafc;
        overflow-x: hidden;
    }

    .px-poly-bg {
        position: fixed;
        inset: 0;
        pointer-events: none;
        z-index: 0;
        background: linear-gradient(135deg, rgba(16, 185, 129, 0.22) 0%, transparent 44%), linear-gradient(315deg, rgba(59, 130, 246, 0.2) 0%, transparent 48%);
        clip-path: polygon(0 0, 100% 0, 100% 40%, 64% 64%, 20% 88%, 0 70%);
    }

    .px-board {
        position: relative;
        z-index: 1;
        width: 100%;
        max-width: 1080px;
        padding: 28px 32px 34px;
        background: #182235;
        border: 4px solid #050811;
        box-shadow: 8px 8px 0 #050811;
        clip-path: polygon( 0 14px, 14px 0, calc(100% - 14px) 0, 100% 14px, 100% calc(100% - 14px), calc(100% - 14px) 100%, 14px 100%, 0 calc(100% - 14px) );
        text-align: center;
        box-sizing: border-box;
    }

    .fullscreen-btn {
        position: absolute;
        top: 18px;
        right: 20px;
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 7px 12px;
        border: 3px solid #050811;
        box-shadow: 3px 3px 0 #050811;
        background: #334155;
        color: #f8fafc;
        font-family: inherit;
        font-size: 12px;
        font-weight: 900;
        cursor: pointer;
        z-index: 5;
    }

        .fullscreen-btn.active {
            background: #0284c7;
            color: #e0f2fe;
        }

        .fullscreen-btn:active {
            transform: translate(2px, 2px);
            box-shadow: 1px 1px 0 #050811;
        }

    .fullscreen-notice {
        margin: 0 0 10px;
        font-size: 12px;
        color: #fde047;
        font-weight: 800;
    }

    .px-stage.is-fullscreen {
        width: 100vw;
        height: 100vh;
        padding: 20px 28px;
    }

        .px-stage.is-fullscreen .px-board {
            max-width: 100%;
            height: 100%;
            display: flex;
            flex-direction: column;
            justify-content: space-between;
        }

        .px-stage.is-fullscreen .scoreboard {
            flex: 1;
            margin-top: 20px;
            gap: 28px;
        }

        .px-stage.is-fullscreen .team-name {
            font-size: clamp(28px, 3.6vw, 46px);
        }

        .px-stage.is-fullscreen .score-frame {
            flex: 1;
            display: flex;
            align-items: center;
            justify-content: center;
        }

        .px-stage.is-fullscreen .score-box {
            font-size: clamp(104px, 18vw, 200px);
        }

    .header {
        display: flex;
        flex-direction: column;
        align-items: center;
    }

    .live-eyebrow {
        display: inline-flex;
        align-items: center;
        gap: 8px;
        font-size: 11px;
        font-weight: 900;
        letter-spacing: 0.16em;
        color: #6ee7b7;
        background: #12382b;
        border: 2px solid #050811;
        padding: 3px 10px;
        margin-bottom: 8px;
    }

    .pulse-dot {
        width: 8px;
        height: 8px;
        background: #64748b;
    }

        .pulse-dot.進行中 {
            background: #22c55e;
        }

        .pulse-dot.中場暫停 {
            background: #f59e0b;
        }

        .pulse-dot.已結束 {
            background: #ef4444;
        }

    .main-title {
        margin: 0;
        font-size: clamp(24px, 3.2vw, 34px);
        font-weight: 900;
        color: #fef08a;
        text-shadow: 3px 3px 0 #050811;
        letter-spacing: 0.04em;
    }

    .event-banner {
        margin-top: 10px;
        padding: 6px 18px;
        background: #0c4a6e;
        border: 3px solid #050811;
        box-shadow: 4px 4px 0 #050811;
        color: #bae6fd;
        font-size: clamp(15px, 1.9vw, 19px);
        font-weight: 800;
    }

    .court-selector {
        margin: 16px 0 12px;
        display: flex;
        justify-content: center;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
    }

    .selector-label {
        font-size: 13px;
        font-weight: 800;
        color: #cbd5e1;
    }

    .select-board {
        padding: 7px 14px;
        font-family: inherit;
        font-size: 14px;
        font-weight: 800;
        background: #0b1120;
        color: #f8fafc;
        border: 2px solid #34d399;
        cursor: pointer;
    }

    .match-tag {
        background: #0b1120;
        color: #cbd5e1;
        border: 2px solid #050811;
        padding: 5px 10px;
        font-size: 12px;
        font-weight: 800;
    }

    .swap-pill {
        background: #4f46e5;
        color: #eef2ff;
        border: 2px solid #050811;
        padding: 5px 10px;
        font-size: 12px;
        font-weight: 900;
    }

    .board-status-bar {
        display: flex;
        justify-content: center;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
        padding: 12px 14px;
        background: #0f172a;
        border: 3px solid #050811;
        width: 100%;
        box-sizing: border-box;
    }

    .status-pill {
        padding: 5px 14px;
        border: 2px solid #050811;
        font-weight: 900;
        font-size: 13px;
        background: #334155;
        color: #e2e8f0;
    }

        .status-pill.進行中 {
            background: #16a34a;
            color: #052e16;
        }

        .status-pill.中場暫停 {
            background: #d97706;
            color: #fffbeb;
        }

        .status-pill.已結束 {
            background: #dc2626;
            color: #fef2f2;
        }

    .set-indicator {
        font-size: 14px;
        font-weight: 800;
        color: #e2e8f0;
        background: #1e293b;
        border: 2px solid #050811;
        padding: 5px 12px;
    }

        .set-indicator strong {
            color: #7dd3fc;
        }

    .referee-badge {
        font-size: 13px;
        font-weight: 800;
        color: #e0e7ff;
        background: #312e81;
        border: 2px solid #050811;
        padding: 5px 12px;
    }

    .board-timer {
        font-size: 18px;
        font-weight: 900;
        color: #facc15;
        background: #080d18;
        border: 2px solid #facc15;
        padding: 4px 12px;
    }

    .scoreboard {
        display: flex;
        justify-content: center;
        align-items: stretch;
        gap: 20px;
        margin-top: 24px;
    }

    .px-panel {
        background: #111827;
        border: 3px solid #050811;
        box-shadow: 6px 6px 0 #050811;
        clip-path: polygon( 0 12px, 12px 0, calc(100% - 12px) 0, 100% 12px, 100% calc(100% - 12px), calc(100% - 12px) 100%, 12px 100%, 0 calc(100% - 12px) );
    }

    .team-card {
        flex: 1;
        min-width: 0;
        padding: 20px 24px 26px;
        display: flex;
        flex-direction: column;
        justify-content: space-between;
    }

        .team-card.serving {
            background: #0f2c23;
            border-color: #10b981;
        }

    .card-top-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
        min-height: 28px;
        gap: 8px;
    }

    .side-badge {
        font-size: 11px;
        font-weight: 900;
        padding: 3px 10px;
        border: 2px solid #050811;
    }

        .side-badge.a {
            background: #2563eb;
            color: #eff6ff;
        }

        .side-badge.b {
            background: #d97706;
            color: #fffbeb;
        }

    .server-tag {
        background: #10b981;
        color: #052e16;
        border: 2px solid #050811;
        padding: 3px 10px;
        font-size: 12px;
        font-weight: 900;
    }

    .team-name {
        margin: 14px 0 10px;
        font-size: clamp(22px, 2.8vw, 32px);
        font-weight: 900;
        color: #f8fafc;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
    }

    .score-frame {
        padding: 14px 16px;
        background: #080d18;
        border: 3px solid #facc15;
    }

    .score-box {
        font-size: clamp(76px, 11vw, 120px);
        font-weight: 900;
        line-height: 1;
        color: #facc15;
        text-shadow: 4px 4px 0 #050811;
    }

    .vs-divider {
        display: flex;
        align-items: center;
        justify-content: center;
    }

    .vs-text {
        font-size: 20px;
        font-weight: 900;
        color: #fde047;
        background: #1e293b;
        border: 3px solid #050811;
        box-shadow: 4px 4px 0 #050811;
        padding: 8px 12px;
    }

    @media (max-width: 780px) {
        .px-board {
            padding: 20px 14px 24px;
        }

        .fullscreen-btn {
            position: static;
            margin-bottom: 12px;
        }

        .scoreboard {
            flex-direction: column;
            gap: 14px;
            margin-top: 18px;
        }
    }
</style>