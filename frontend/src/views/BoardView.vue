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
        const isStillValid = courtOptions.value.some(opt => opt.value === selectedCourtId.value)
        if (!isStillValid) {
          await switchBoardCourt('court_1')
        }
      }
}

onMounted(async () => {
      totalCourts.value = resolveCourtCount()

      if (route.query.court) {
        const requestedCourt = String(route.query.court)
        const isValidCourt = courtOptions.value.some(opt => opt.value === requestedCourt)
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
    <div ref="stageRef" class="board-stage" :class="{ 'is-fullscreen': isFullscreen }">
        <div class="board-container">
            <button type="button"
                    class="fullscreen-btn"
                    :class="{ active: isFullscreen }"
                    :title="isFullscreen ? '退出全螢幕 (ESC)' : '進入全螢幕模式'"
                    @click="toggleFullscreen">
                <span>{{ isFullscreen ? '⛶' : '⛶' }}</span>
                <span>{{ isFullscreen ? '退出全螢幕' : '全螢幕模式' }}</span>
            </button>

            <p v-if="fullscreenNotice" class="fullscreen-notice">{{ fullscreenNotice }}</p>

            <header class="header">
                <div class="header-top">
                    <div class="live-eyebrow">
                        <span class="pulse-dot" :class="matchStatus"></span>
                        <span>LIVE BROADCAST SCOREBOARD</span>
                    </div>
                    <h1 class="main-title">🏆 現場即時比分大看板</h1>
                    <div class="event-banner">{{ matchTitleDisplay }}</div>
                </div>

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
                ? '🔴 實況進行中'
                : matchStatus === '中場暫停'
                  ? '⏸ 中場暫停'
                  : matchStatus === '已結束'
                    ? '🏁 比賽已結束'
                    : '⏳ 賽事準備中'
                        }}
                    </span>
                    <span class="set-indicator">
                        第 {{ currentSet }} 局 · 局數 <strong>{{ setA }} : {{ setB }}</strong>
                    </span>
                    <span class="referee-badge">👨‍⚖️ 裁判：{{ refereeName || '未設定' }}</span>
                    <span class="board-timer">⏱️ {{ formatTime(elapsedSeconds) }}</span>
                </div>
            </header>

            <main class="scoreboard">
                <section class="team-card"
                         :class="{ serving: leftBoardTeam.isServing && matchStatus === '進行中' }">
                    <div class="card-top-row">
                        <span class="side-badge">左方 · {{ leftBoardTeam.code }} 區</span>
                        <span v-if="leftBoardTeam.isServing && matchStatus === '進行中'" class="server-tag">
                            🏸 發球中
                        </span>
                    </div>
                    <h2 class="team-name" :title="leftBoardTeam.name">{{ leftBoardTeam.name }}</h2>
                    <div class="score-frame">
                        <div class="score-box">{{ leftBoardTeam.score }}</div>
                    </div>
                </section>

                <div class="vs-divider" aria-hidden="true">
                    <span class="vs-line"></span>
                    <span class="vs-text">VS</span>
                    <span class="vs-line"></span>
                </div>

                <section class="team-card"
                         :class="{ serving: rightBoardTeam.isServing && matchStatus === '進行中' }">
                    <div class="card-top-row">
                        <span class="side-badge">右方 · {{ rightBoardTeam.code }} 區</span>
                        <span v-if="rightBoardTeam.isServing && matchStatus === '進行中'" class="server-tag">
                            🏸 發球中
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
    .board-stage {
        min-height: 100vh;
        padding: 28px 20px;
        box-sizing: border-box;
        background: radial-gradient(circle at 15% 10%, rgba(56, 189, 248, 0.14), transparent 36%), radial-gradient(circle at 85% 15%, rgba(16, 185, 129, 0.12), transparent 38%), linear-gradient(180deg, #060b16 0%, #0b1324 100%);
        display: flex;
        align-items: center;
        justify-content: center;
        font-family: 'Noto Sans TC', 'Inter', 'Segoe UI', system-ui, -apple-system, sans-serif;
    }

    .board-container {
        position: relative;
        width: 100%;
        max-width: 1080px;
        padding: 32px 36px 38px;
        background: rgba(15, 23, 42, 0.88);
        backdrop-filter: blur(14px);
        color: #f8fafc;
        border-radius: 28px;
        border: 1px solid rgba(148, 163, 184, 0.18);
        box-shadow: 0 25px 60px rgba(0, 0, 0, 0.55), inset 0 1px 0 rgba(255, 255, 255, 0.08);
        text-align: center;
        box-sizing: border-box;
        transition: max-width 0.25s ease, padding 0.25s ease, border-radius 0.25s ease;
    }

    .fullscreen-btn {
        position: absolute;
        top: 22px;
        right: 24px;
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 8px 14px;
        border-radius: 12px;
        border: 1px solid rgba(148, 163, 184, 0.28);
        background: rgba(30, 41, 59, 0.85);
        color: #e2e8f0;
        font-size: 13px;
        font-weight: 700;
        cursor: pointer;
        z-index: 5;
        transition: background 0.2s ease, border-color 0.2s ease, transform 0.15s ease;
    }

        .fullscreen-btn:hover {
            background: rgba(51, 65, 85, 0.95);
            border-color: #38bdf8;
            color: #ffffff;
            transform: translateY(-1px);
        }

        .fullscreen-btn.active {
            background: rgba(14, 165, 233, 0.2);
            border-color: #38bdf8;
            color: #bae6fd;
        }

    .fullscreen-notice {
        margin: 0 0 10px;
        font-size: 13px;
        color: #fbbf24;
    }

    /* 全螢幕模式下的放大與沉浸式調整 */
    .board-stage.is-fullscreen {
        width: 100vw;
        height: 100vh;
        padding: 24px 32px;
    }

        .board-stage.is-fullscreen .board-container {
            max-width: 100%;
            height: 100%;
            border-radius: 20px;
            display: flex;
            flex-direction: column;
            justify-content: space-between;
            padding: 28px 40px 34px;
        }

        .board-stage.is-fullscreen .scoreboard {
            flex: 1;
            margin-top: 24px;
            gap: 32px;
        }

        .board-stage.is-fullscreen .team-name {
            font-size: clamp(28px, 3.6vw, 46px);
        }

        .board-stage.is-fullscreen .score-frame {
            flex: 1;
            display: flex;
            align-items: center;
            justify-content: center;
        }

        .board-stage.is-fullscreen .score-box {
            font-size: clamp(104px, 18vw, 210px);
        }

    .header-top {
        display: flex;
        flex-direction: column;
        align-items: center;
    }

    .live-eyebrow {
        display: inline-flex;
        align-items: center;
        gap: 8px;
        font-size: 11px;
        font-weight: 700;
        letter-spacing: 0.18em;
        color: #94a3b8;
        margin-bottom: 6px;
    }

    .pulse-dot {
        width: 8px;
        height: 8px;
        border-radius: 999px;
        background: #64748b;
    }

        .pulse-dot.進行中 {
            background: #22c55e;
            box-shadow: 0 0 10px #22c55e;
        }

        .pulse-dot.中場暫停 {
            background: #f59e0b;
            box-shadow: 0 0 10px #f59e0b;
        }

        .pulse-dot.已結束 {
            background: #ef4444;
        }

    .main-title {
        margin: 0;
        font-size: clamp(24px, 3.2vw, 34px);
        font-weight: 800;
        letter-spacing: 0.03em;
        background: linear-gradient(90deg, #ffffff 0%, #cbd5e1 100%);
        -webkit-background-clip: text;
        -webkit-text-fill-color: transparent;
    }

    .event-banner {
        display: inline-block;
        margin-top: 12px;
        padding: 7px 22px;
        border-radius: 999px;
        background: linear-gradient(135deg, rgba(14, 165, 233, 0.18), rgba(59, 130, 246, 0.14));
        border: 1px solid rgba(56, 189, 248, 0.45);
        color: #bae6fd;
        font-size: clamp(16px, 2vw, 21px);
        font-weight: 700;
        letter-spacing: 0.04em;
        box-shadow: 0 4px 18px rgba(14, 165, 233, 0.15);
    }

    .court-selector {
        margin: 18px 0 14px;
        display: flex;
        justify-content: center;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
    }

    .selector-label {
        font-size: 14px;
        font-weight: 600;
        color: #94a3b8;
    }

    .select-board {
        padding: 7px 16px;
        font-size: 15px;
        font-weight: 600;
        border-radius: 10px;
        background: #1e293b;
        color: #f8fafc;
        border: 1px solid rgba(148, 163, 184, 0.3);
        outline: none;
        cursor: pointer;
        transition: border-color 0.2s ease, box-shadow 0.2s ease;
    }

        .select-board:hover,
        .select-board:focus {
            border-color: #38bdf8;
            box-shadow: 0 0 0 3px rgba(56, 189, 248, 0.2);
        }

    .match-tag {
        background: rgba(51, 65, 85, 0.75);
        color: #cbd5e1;
        border: 1px solid rgba(148, 163, 184, 0.2);
        padding: 5px 11px;
        border-radius: 8px;
        font-size: 13px;
        font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
    }

    .swap-pill {
        background: linear-gradient(135deg, #4f46e5, #6366f1);
        color: #eef2ff;
        padding: 5px 12px;
        border-radius: 999px;
        font-size: 13px;
        font-weight: 700;
        box-shadow: 0 4px 12px rgba(79, 70, 229, 0.35);
    }

    .board-status-bar {
        display: flex;
        justify-content: center;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
        margin-top: 8px;
        padding: 12px 16px;
        border-radius: 16px;
        background: rgba(2, 6, 23, 0.55);
        border: 1px solid rgba(148, 163, 184, 0.12);
    }

    .status-pill {
        padding: 6px 16px;
        border-radius: 999px;
        font-weight: 700;
        font-size: 14px;
        background: #334155;
        color: #e2e8f0;
        letter-spacing: 0.03em;
    }

        .status-pill.進行中 {
            background: linear-gradient(135deg, #16a34a, #22c55e);
            color: #ffffff;
            box-shadow: 0 4px 14px rgba(34, 197, 94, 0.35);
        }

        .status-pill.中場暫停 {
            background: linear-gradient(135deg, #d97706, #f59e0b);
            color: #ffffff;
            box-shadow: 0 4px 14px rgba(245, 158, 11, 0.3);
        }

        .status-pill.已結束 {
            background: linear-gradient(135deg, #dc2626, #ef4444);
            color: #ffffff;
            box-shadow: 0 4px 14px rgba(239, 68, 68, 0.3);
        }

    .set-indicator {
        font-size: 15px;
        font-weight: 600;
        color: #e2e8f0;
        background: rgba(30, 41, 59, 0.9);
        border: 1px solid rgba(148, 163, 184, 0.18);
        padding: 6px 15px;
        border-radius: 999px;
    }

        .set-indicator strong {
            color: #7dd3fc;
            font-size: 16px;
        }

    .referee-badge {
        font-size: 14px;
        font-weight: 600;
        color: #e0e7ff;
        background: rgba(49, 46, 129, 0.65);
        border: 1px solid rgba(129, 140, 248, 0.45);
        padding: 6px 15px;
        border-radius: 999px;
    }

    .board-timer {
        font-size: 20px;
        font-weight: 800;
        font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
        color: #fde047;
        background: rgba(250, 204, 21, 0.1);
        border: 1px solid rgba(250, 204, 21, 0.28);
        padding: 4px 14px;
        border-radius: 10px;
        letter-spacing: 0.06em;
    }

    .scoreboard {
        display: flex;
        justify-content: center;
        align-items: stretch;
        gap: 24px;
        margin-top: 28px;
    }

    .team-card {
        flex: 1;
        min-width: 0;
        background: linear-gradient(180deg, rgba(30, 41, 59, 0.92) 0%, rgba(15, 23, 42, 0.96) 100%);
        padding: 24px 28px 30px;
        border-radius: 22px;
        border: 2px solid rgba(148, 163, 184, 0.16);
        box-shadow: 0 12px 28px rgba(0, 0, 0, 0.35);
        display: flex;
        flex-direction: column;
        justify-content: space-between;
        transition: transform 0.25s ease, border-color 0.25s ease, background 0.25s ease, box-shadow 0.25s ease;
    }

        .team-card.serving {
            border-color: #10b981;
            background: linear-gradient(180deg, rgba(6, 78, 59, 0.92) 0%, rgba(6, 54, 42, 0.96) 100%);
            box-shadow: 0 14px 36px rgba(16, 185, 129, 0.24), inset 0 0 0 1px rgba(52, 211, 153, 0.25);
            transform: translateY(-2px);
        }

    .card-top-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
        min-height: 30px;
        gap: 8px;
    }

    .side-badge {
        display: inline-block;
        font-size: 12px;
        font-weight: 700;
        letter-spacing: 0.06em;
        color: #94a3b8;
        background: rgba(2, 6, 23, 0.65);
        border: 1px solid rgba(148, 163, 184, 0.18);
        padding: 4px 12px;
        border-radius: 999px;
    }

    .server-tag {
        background: linear-gradient(135deg, #059669, #10b981);
        color: #ffffff;
        padding: 4px 12px;
        border-radius: 999px;
        font-size: 13px;
        font-weight: 700;
        box-shadow: 0 4px 12px rgba(16, 185, 129, 0.4);
    }

    .team-name {
        margin: 14px 0 8px;
        font-size: clamp(22px, 2.8vw, 32px);
        font-weight: 800;
        color: #f1f5f9;
        line-height: 1.25;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
    }

    .score-frame {
        margin-top: 8px;
        padding: 12px 16px;
        border-radius: 18px;
        background: rgba(2, 6, 23, 0.52);
        border: 1px solid rgba(148, 163, 184, 0.12);
    }

    .score-box {
        font-size: clamp(76px, 11vw, 124px);
        font-weight: 900;
        line-height: 1;
        font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
        color: #facc15;
        text-shadow: 0 6px 24px rgba(250, 204, 21, 0.25);
    }

    .vs-divider {
        display: flex;
        flex-direction: column;
        align-items: center;
        justify-content: center;
        gap: 10px;
        padding: 0 2px;
    }

    .vs-line {
        width: 2px;
        height: 44px;
        background: linear-gradient(180deg, transparent, rgba(148, 163, 184, 0.4), transparent);
    }

    .vs-text {
        font-size: 22px;
        font-weight: 900;
        letter-spacing: 0.12em;
        color: #94a3b8;
        background: rgba(30, 41, 59, 0.85);
        border: 1px solid rgba(148, 163, 184, 0.2);
        padding: 8px 10px;
        border-radius: 10px;
    }

    @media (max-width: 780px) {
        .board-container {
            padding: 22px 18px 26px;
            border-radius: 22px;
        }

        .fullscreen-btn {
            position: static;
            margin-bottom: 12px;
        }

        .scoreboard {
            flex-direction: column;
            gap: 14px;
            margin-top: 20px;
        }

        .vs-divider {
            flex-direction: row;
            gap: 12px;
        }

        .vs-line {
            width: 56px;
            height: 2px;
            background: linear-gradient(90deg, transparent, rgba(148, 163, 184, 0.4), transparent);
        }

        .vs-text {
            font-size: 16px;
            padding: 4px 12px;
        }
    }
</style>