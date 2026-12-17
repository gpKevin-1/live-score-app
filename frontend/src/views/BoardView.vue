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
    <div class="board-container">
        <header class="header">
            <h1>🏆 現場即時比分大看板 (Live View)</h1>
            <div class="event-banner">{{ matchTitleDisplay }}</div>

            <div class="court-selector">
                <label for="board-court-select">選擇觀看場地：</label>
                <select id="board-court-select"
                        v-model="selectedCourtId"
                        @change="switchBoardCourt(selectedCourtId)"
                        class="select-board">
                    <option v-for="opt in courtOptions" :key="opt.value" :value="opt.value">
                        {{ opt.label }}
                    </option>
                </select>
                <span v-if="currentMatchId" class="match-tag">{{ currentMatchId }}</span>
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
                <span class="set-indicator">第 {{ currentSet }} 局（局數 {{ setA }} : {{ setB }}）</span>
                <span class="referee-badge">👨‍⚖️ 裁判：{{ refereeName || '未設定' }}</span>
                <span class="board-timer">⏱️ {{ formatTime(elapsedSeconds) }}</span>
            </div>
        </header>

        <div class="scoreboard">
            <div class="team-card" :class="{ serving: leftBoardTeam.isServing && matchStatus === '進行中' }">
                <div v-if="leftBoardTeam.isServing && matchStatus === '進行中'" class="server-tag">🏸 發球中</div>
                <div class="side-badge">左方 · {{ leftBoardTeam.code }} 區</div>
                <h2 class="team-name">{{ leftBoardTeam.name }}</h2>
                <div class="score-box">{{ leftBoardTeam.score }}</div>
            </div>

            <div class="vs-divider">VS</div>

            <div class="team-card" :class="{ serving: rightBoardTeam.isServing && matchStatus === '進行中' }">
                <div v-if="rightBoardTeam.isServing && matchStatus === '進行中'" class="server-tag">🏸 發球中</div>
                <div class="side-badge">右方 · {{ rightBoardTeam.code }} 區</div>
                <h2 class="team-name">{{ rightBoardTeam.name }}</h2>
                <div class="score-box">{{ rightBoardTeam.score }}</div>
            </div>
        </div>
    </div>
</template>

<style scoped>
    .board-container {
        max-width: 900px;
        margin: 30px auto;
        padding: 30px;
        background-color: #0f172a;
        color: white;
        border-radius: 20px;
        text-align: center;
        font-family: sans-serif;
    }

    .event-banner {
        display: inline-block;
        margin-top: 8px;
        padding: 6px 18px;
        border-radius: 999px;
        background: #1e293b;
        border: 1px solid #38bdf8;
        color: #7dd3fc;
        font-size: 20px;
        font-weight: bold;
    }

    .court-selector {
        margin: 15px 0;
        font-size: 16px;
        display: flex;
        justify-content: center;
        align-items: center;
        flex-wrap: wrap;
        gap: 10px;
    }

    .select-board {
        padding: 6px 14px;
        font-size: 16px;
        border-radius: 6px;
        background: #1e293b;
        color: white;
        border: 1px solid #475569;
    }

    .match-tag {
        background: #334155;
        color: #94a3b8;
        padding: 4px 10px;
        border-radius: 6px;
        font-size: 13px;
        font-family: monospace;
    }

    .swap-pill {
        background: #4f46e5;
        color: #eef2ff;
        padding: 4px 10px;
        border-radius: 999px;
        font-size: 13px;
        font-weight: bold;
    }

    .board-status-bar {
        display: flex;
        justify-content: center;
        align-items: center;
        flex-wrap: wrap;
        gap: 16px;
        margin-top: 15px;
    }

    .status-pill {
        padding: 6px 16px;
        border-radius: 20px;
        font-weight: bold;
        font-size: 14px;
        background: #334155;
        color: #e2e8f0;
    }

        .status-pill.進行中 {
            background-color: #22c55e;
            color: white;
        }

        .status-pill.中場暫停 {
            background-color: #f59e0b;
            color: white;
        }

        .status-pill.已結束 {
            background-color: #ef4444;
            color: white;
        }

    .set-indicator {
        font-size: 15px;
        font-weight: bold;
        color: #cbd5e1;
        background: #1e293b;
        padding: 5px 14px;
        border-radius: 16px;
    }

    .referee-badge {
        font-size: 14px;
        font-weight: bold;
        color: #e0e7ff;
        background: #312e81;
        border: 1px solid #6366f1;
        padding: 5px 14px;
        border-radius: 16px;
    }

    .board-timer {
        font-size: 20px;
        font-weight: bold;
        font-family: monospace;
        color: #facc15;
    }

    .scoreboard {
        display: flex;
        justify-content: center;
        align-items: center;
        gap: 30px;
        margin-top: 30px;
    }

    .team-card {
        flex: 1;
        background: #1e293b;
        padding: 25px;
        border-radius: 16px;
        border: 3px solid transparent;
        position: relative;
    }

        .team-card.serving {
            border-color: #10b981;
            background-color: #064e3b;
        }

    .side-badge {
        display: inline-block;
        font-size: 12px;
        color: #94a3b8;
        background: #0f172a;
        padding: 2px 10px;
        border-radius: 999px;
        margin-bottom: 6px;
    }

    .server-tag {
        position: absolute;
        top: 15px;
        right: 20px;
        background-color: #10b981;
        color: white;
        padding: 4px 12px;
        border-radius: 6px;
        font-size: 14px;
    }

    .team-name {
        font-size: 22px;
        margin-bottom: 6px;
        color: #e2e8f0;
    }

    .score-box {
        font-size: 100px;
        font-weight: bold;
        color: #facc15;
        margin: 10px 0;
    }

    .vs-divider {
        font-size: 32px;
        font-weight: bold;
        color: #64748b;
    }
</style>