<script setup>
import { ref, computed, watch } from 'vue'

const props = defineProps({
      open: { type: Boolean, default: false },
      drawConfigs: { type: Object, default: () => ({}) },
      defaultCourtCount: { type: Number, default: 4 },
      allowDispatch: { type: Boolean, default: false },
      readOnlySchedule: { type: Boolean, default: false },
      syncNonce: { type: Number, default: 0 },
      courts: { type: Array, default: () => [] },
      matchHistory: { type: Array, default: () => [] }
})

const emit = defineEmits([
      'close',
      'dispatch-to-court',
      'add-to-queue',
      'saved'
])

const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, '')
const STORAGE_TIMETABLE_KEY = 'tournament_saved_timetables_v1'

const timetableCourtCount = ref(props.defaultCourtCount || 4)
const startTimeStr = ref('09:00')
const matchDurationMin = ref(25)
const bufferMin = ref(5)
const restSlotsRequired = ref(1)
const selectedCategoryFilter = ref('ALL')

const isExportingImage = ref(false)
const isSaving = ref(false)
const isLoadingSaved = ref(false)
const saveBanner = ref('')
const saveBannerType = ref('success') // 'success' | 'warn' | 'error'
const savedSnapshotMeta = ref(null)
const loadedSavedSnapshot = ref(null)
const fallbackAllSnapshot = ref(null)

watch(
      () => props.defaultCourtCount,
      (val) => {
        if (!loadedSavedSnapshot.value && val && val >= 1 && val <= 8) {
          timetableCourtCount.value = val
        }
      }
)

const getTimetableKey = (catFilter) => {
      const clean = String(catFilter || 'ALL').trim()
      return clean === 'ALL' ? 'ALL' : `cat_${clean}`
}

const readLocalTimetables = () => {
      try {
        const raw = localStorage.getItem(STORAGE_TIMETABLE_KEY)
        if (!raw) return {}
        const parsed = JSON.parse(raw)
        return parsed && typeof parsed === 'object' ? parsed : {}
      } catch {
        return {}
      }
}

const writeLocalTimetable = (key, payload) => {
      try {
        const all = readLocalTimetables()
        all[key] = payload
        localStorage.setItem(STORAGE_TIMETABLE_KEY, JSON.stringify(all))
      } catch (err) {
        console.warn('寫入本機時間表快取失敗:', err)
      }
}

const normalizeSnapshot = (raw) => {
      if (!raw || typeof raw !== 'object') return null
      if (raw.exists === false || raw.Exists === false) return null

      const rows = Array.isArray(raw.rows)
        ? raw.rows
        : Array.isArray(raw.Rows)
          ? raw.Rows
          : null
      if (!rows || rows.length === 0) return null

      const settings = raw.settings || raw.Settings || {}
      const courtCountVal =
        Number(raw.courtCount ?? raw.CourtCount ?? settings.courtCount ?? 4) || 4
      const startTimeVal =
        raw.startTime ?? raw.StartTime ?? settings.startTime ?? '09:00'
      const durationVal =
        Number(
          raw.matchDurationMin ??
            raw.MatchDurationMin ??
            settings.matchDurationMin ??
            25
        ) || 25
      const bufferVal = Number(
        raw.bufferMin ?? raw.BufferMin ?? settings.bufferMin ?? 5
      )
      const restVal = Number(
        raw.restSlotsRequired ??
          raw.RestSlotsRequired ??
          settings.restSlotsRequired ??
          1
      )
      const rawUpdated = raw.updatedAt || raw.UpdatedAt || ''

      return {
        rows,
        courtCount: Math.max(1, Math.min(8, courtCountVal)),
        startTime: startTimeVal,
        matchDurationMin: durationVal,
        bufferMin: bufferVal,
        restSlotsRequired: restVal,
        updatedAtLabel: rawUpdated
          ? String(rawUpdated).includes('T')
            ? new Date(rawUpdated).toLocaleString('zh-TW', { hour12: false })
            : String(rawUpdated)
          : ''
      }
}

const extractCategoryRowsFromSnapshot = (snap, categoryName) => {
      if (!snap || !Array.isArray(snap.rows)) return null
      const targetCat = String(categoryName || '').trim()
      if (!targetCat || targetCat === 'ALL') return snap.rows

      const filteredRows = []
      for (let i = 0; i < snap.rows.length; i++) {
        const r = snap.rows[i]
        const rawCells = Array.isArray(r.cells) ? r.cells : []
        const matchedCells = rawCells.map((cell) => {
          if (!cell) return null
          return cell.eventCategory === targetCat ? cell : null
        })

        if (matchedCells.some(Boolean)) {
          filteredRows.push({
            ...r,
            slotIndex: r.slotIndex || i + 1,
            cells: matchedCells
          })
        }
      }

      return filteredRows.length > 0 ? filteredRows : null
}

const hasAnyMatchesInCategory = (cfg) => {
      const prelim = Array.isArray(cfg?.matches) ? cfg.matches.length : 0
      const playoff = Array.isArray(cfg?.playoffMatches)
        ? cfg.playoffMatches.length
        : 0
      return prelim + playoff > 0
}

const drawnCategories = computed(() => {
      const map = props.drawConfigs || {}
      return Object.keys(map).filter((cat) => hasAnyMatchesInCategory(map[cat]))
})

const normalizeName = (name) => String(name || '').trim().toLowerCase()

const extractParticipantKeys = (teamName) => {
      const raw = String(teamName || '').trim()
      if (!raw) return []

      const keys = new Set([raw.toLowerCase()])
      const parts = raw
        .split(/[\/／&+、,，和與\-—–()（）\[\]\s]+/)
        .map((s) => s.trim())
        .filter((s) => s.length >= 2)

      for (const p of parts) {
        keys.add(p.toLowerCase())
      }

      return Array.from(keys)
}

const getMatchParticipantKeys = (match) => {
      return Array.from(
        new Set([
          ...extractParticipantKeys(match?.teamA),
          ...extractParticipantKeys(match?.teamB)
        ])
      )
}

const resolveStageCode = (match, fallbackIsPlayoff = false) => {
      const raw = String(match?.stageCode || '').trim().toUpperCase()
      if (raw === 'PLAYOFF' || raw === 'PRELIM') return raw
      if (fallbackIsPlayoff || match?.stageType === 'playoff') return 'PLAYOFF'
      return 'PRELIM'
}

const resolveHistoryStageCode = (rec) => {
      const rawStage = String(rec?.stageCode || rec?.stageType || '')
        .trim()
        .toUpperCase()
      if (rawStage === 'PLAYOFF') return 'PLAYOFF'
      if (rawStage === 'PRELIM' || rawStage === 'GROUP') return 'PRELIM'

      const roundText = `${rec?.round || ''} ${rec?.poolName || ''}`
      if (/複賽|決賽|準決賽|會師|晉級/.test(roundText)) return 'PLAYOFF'
      return 'PRELIM'
}

const buildStagePairKey = (cat, stageCode, teamA, teamB) => {
      const a = normalizeName(teamA)
      const b = normalizeName(teamB)
      if (!a || !b) return ''
      const sorted = [a, b].sort().join('__vs__')
      const categoryKey = normalizeName(cat) || '*'
      const stageKey = stageCode || 'PRELIM'
      return `${categoryKey}::${stageKey}::${sorted}`
}

const finishedHistoryIndex = computed(() => {
      const finishedPairKeys = new Set()
      const finishedPlayerKeysByCat = new Map()

      const historyList = Array.isArray(props.matchHistory) ? props.matchHistory : []

      for (const rec of historyList) {
        const teamA = rec?.teamA || ''
        const teamB = rec?.teamB || ''
        const cat = rec?.eventCategory || ''
        const catKey = normalizeName(cat) || '*'
        const stageCode = resolveHistoryStageCode(rec)

        const pairKey = buildStagePairKey(cat, stageCode, teamA, teamB)
        if (pairKey) {
          finishedPairKeys.add(pairKey)
        }

        const playerKeys = [
          ...extractParticipantKeys(teamA),
          ...extractParticipantKeys(teamB)
        ]

        if (!finishedPlayerKeysByCat.has(catKey)) {
          finishedPlayerKeysByCat.set(catKey, new Set())
        }
        const catSet = finishedPlayerKeysByCat.get(catKey)

        for (const k of playerKeys) {
          catSet.add(k)
        }
      }

      return {
        finishedPairKeys,
        finishedPlayerKeysByCat
      }
})

const evaluateMatchHistoryStatus = (match, categoryName) => {
      const cat = match?.eventCategory || categoryName || ''
      const catKey = normalizeName(cat) || '*'
      const matchStage = resolveStageCode(
        match,
        match?.stageCode === 'PLAYOFF' ||
          /複賽|決賽|準決賽|會師|晉級/.test(
            `${match?.round || ''} ${match?.poolName || ''}`
          )
      )
      const { finishedPairKeys, finishedPlayerKeysByCat } =
        finishedHistoryIndex.value

      const exactStagePairKey = buildStagePairKey(
        cat,
        matchStage,
        match?.teamA,
        match?.teamB
      )
      const isFinishedMatch = Boolean(
        exactStagePairKey && finishedPairKeys.has(exactStagePairKey)
      )

      const keys = getMatchParticipantKeys(match)
      const catPlayerSet = finishedPlayerKeysByCat.get(catKey)
      const hasFinishedPlayer = keys.some((k) => catPlayerSet && catPlayerSet.has(k))

      return {
        isFinishedMatch,
        hasFinishedPlayer
      }
}

const resolveRoundCode = (match, stageCode, fallbackIdx = 0) => {
      if (stageCode !== 'PLAYOFF') return 0

      const codeVal = Number(match?.roundCode)
      if (Number.isFinite(codeVal) && codeVal >= 1) {
        return Math.floor(codeVal)
      }

      const explicitNum = Number(match?.playoffRoundNumber)
      if (Number.isFinite(explicitNum) && explicitNum >= 1) {
        return Math.floor(explicitNum)
      }

      const text = `${match?.round || ''} ${match?.poolName || ''}`
      const roundMatch = text.match(/第\s*(\d+)\s*輪/)
      if (roundMatch) {
        const base = Number(roundMatch[1]) || 1
        if (text.includes('種子會師') || text.includes('支線會師')) return base + 10
        return base
      }
      if (text.includes('冠軍決賽') || text.includes('決賽')) return 99
      if (text.includes('準決賽')) return 50
      return Math.max(1, fallbackIdx + 1)
}

const orderedMatches = computed(() => {
      const map = props.drawConfigs || {}
      const targetCategories =
        selectedCategoryFilter.value === 'ALL'
          ? drawnCategories.value
          : drawnCategories.value.filter((cat) => cat === selectedCategoryFilter.value)

      const categoryQueues = targetCategories.map((cat, catIdx) => {
        const rawPrelim = Array.isArray(map[cat]?.matches) ? map[cat].matches : []
        const rawPlayoff = Array.isArray(map[cat]?.playoffMatches)
          ? map[cat].playoffMatches
          : []

        const prelimItems = rawPrelim.map((m, idx) => {
          const historyStatus = evaluateMatchHistoryStatus(m, cat)
          const stageCode = resolveStageCode(m, false)
          return {
            ...m,
            eventCategory: m.eventCategory || cat,
            stageType: stageCode === 'PLAYOFF' ? 'playoff' : 'prelim',
            stageCode,
            roundCode: 0,
            playoffRoundNumber: 0,
            bracketCode: m.bracketCode || m.poolId || '',
            categoryOrder: catIdx + 1,
            orderIndex: idx + 1,
            participantKeys: getMatchParticipantKeys(m),
            isFinishedMatch: historyStatus.isFinishedMatch,
            hasFinishedPlayer: historyStatus.hasFinishedPlayer
          }
        })

        const playoffItems = rawPlayoff
          .map((m, idx) => {
            const historyStatus = evaluateMatchHistoryStatus(m, cat)
            const stageCode = resolveStageCode(m, true)
            const roundCode = resolveRoundCode(m, stageCode, idx)
            const playoffNum = Number(m?.playoffNumber) || idx + 1
            return {
              ...m,
              playoffNumber: playoffNum,
              eventCategory: m.eventCategory || cat,
              poolName: m.poolName || m.round || `複賽${playoffNum}`,
              stageType: stageCode === 'PLAYOFF' ? 'playoff' : 'prelim',
              stageCode,
              roundCode,
              playoffRoundNumber: roundCode,
              bracketCode: m.bracketCode || m.poolId || 'PLAYOFF',
              categoryOrder: catIdx + 1,
              rawPlayoffIndex: idx,
              participantKeys: getMatchParticipantKeys(m),
              isFinishedMatch: historyStatus.isFinishedMatch,
              hasFinishedPlayer: historyStatus.hasFinishedPlayer
            }
          })
          .sort((a, b) => {
            if (a.roundCode !== b.roundCode) {
              return a.roundCode - b.roundCode
            }
            if ((a.playoffNumber || 0) !== (b.playoffNumber || 0)) {
              return (a.playoffNumber || 0) - (b.playoffNumber || 0)
            }
            return a.rawPlayoffIndex - b.rawPlayoffIndex
          })
          .map((item, idx) => ({
            ...item,
            orderIndex: prelimItems.length + idx + 1
          }))

        return [...prelimItems, ...playoffItems]
      })

      const result = []
      let hasRemaining = true
      let round = 0

      while (hasRemaining) {
        hasRemaining = false
        for (let b = 0; b < categoryQueues.length; b++) {
          if (categoryQueues[b].length > 0) {
            hasRemaining = true
            const nextMatch = categoryQueues[b].shift()
            result.push({
              ...nextMatch,
              interleaveRank: result.length,
              interleaveRound: round + 1
            })
          }
        }
        round++
      }

      return result
})

const courtHeaders = computed(() => {
      const count = Math.max(1, Math.min(8, Number(timetableCourtCount.value) || 4))
      return Array.from({ length: count }, (_, i) => {
        const matchedCourt = Array.isArray(props.courts) ? props.courts[i] : null
        return {
          index: i + 1,
          courtId: matchedCourt?.courtId || `court_${i + 1}`,
          label: matchedCourt?.name
            ? matchedCourt.name.split(' (')[0]
            : `第 ${i + 1} 場地`,
          shortLabel: `第 ${i + 1} 場地`
        }
      })
})

const parseStartMinutes = (hhmm) => {
      const parts = String(hhmm || '09:00').split(':')
      const h = Number(parts[0])
      const m = Number(parts[1])
      if (Number.isNaN(h) || Number.isNaN(m)) return 9 * 60
      return Math.max(0, Math.min(23, h)) * 60 + Math.max(0, Math.min(59, m))
}

const formatMinutesToClock = (totalMins) => {
      const normalized = (((totalMins % (24 * 60)) + 24 * 60) % (24 * 60))
      const h = Math.floor(normalized / 60)
      const m = normalized % 60
      return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}`
}

const computedTimetableResult = computed(() => {
      const cols = courtHeaders.value.length
      const pending = [...orderedMatches.value]
      const baseMins = parseStartMinutes(startTimeStr.value)
      const duration = Math.max(5, Number(matchDurationMin.value) || 25)
      const slotStep = duration + Math.max(0, Number(bufferMin.value) || 0)
      const restGap = Math.max(0, Number(restSlotsRequired.value) || 0)

      const lastPlayedSlotByKey = new Map()
      const lastPrelimSlotByCategory = new Map()
      const lastPlayoffRoundSlotMap = new Map()

      const rows = []
      let slotIdx = 0
      let backToBackWarningCount = 0
      let byeSlotCount = 0
      let finishedMatchCount = 0

      const maxSlots = Math.max(pending.length * 4 + 30, 160)

      const hasRemainingPrelimForCategory = (categoryName) => {
        return pending.some(
          (m) => m.eventCategory === categoryName && m.stageCode === 'PRELIM'
        )
      }

      const hasRemainingEarlierPlayoffRound = (categoryName, targetRoundCode) => {
        return pending.some(
          (m) =>
            m.eventCategory === categoryName &&
            m.stageCode === 'PLAYOFF' &&
            (m.roundCode || 1) < targetRoundCode
        )
      }

      const canScheduleItemInSlot = (
        item,
        currentSlotIdx,
        prelimCategoriesInCurrentSlot,
        playoffCategoriesInCurrentSlot
      ) => {
        const cat = item.eventCategory

        if (item.stageCode === 'PLAYOFF') {
          const roundCode = item.roundCode || 1

          if (hasRemainingPrelimForCategory(cat)) return false
          if (prelimCategoriesInCurrentSlot.has(cat)) return false

          const lastPrelimSlot = lastPrelimSlotByCategory.get(cat)
          if (lastPrelimSlot !== undefined && currentSlotIdx <= lastPrelimSlot) {
            return false
          }

          if (hasRemainingEarlierPlayoffRound(cat, roundCode)) {
            return false
          }

          if (playoffCategoriesInCurrentSlot.has(cat)) {
            return false
          }

          for (const [key, prevLastSlot] of lastPlayoffRoundSlotMap.entries()) {
            const prefix = `${cat}::round_`
            if (key.startsWith(prefix)) {
              const prevRound = Number(key.slice(prefix.length)) || 0
              if (prevRound < roundCode && currentSlotIdx <= prevLastSlot) {
                return false
              }
            }
          }
        }

        return true
      }

      while (pending.length > 0 && slotIdx < maxSlots) {
        const busyKeysInSlot = new Set()
        const prelimCategoriesInSlot = new Set()
        const playoffCategoriesInSlot = new Set()
        const cells = Array.from({ length: cols }, () => null)

        for (let c = 0; c < cols; c++) {
          let chosenIdx = pending.findIndex((item) => {
            if (
              !canScheduleItemInSlot(
                item,
                slotIdx,
                prelimCategoriesInSlot,
                playoffCategoriesInSlot
              )
            ) {
              return false
            }
            const keys = item.participantKeys || []
            const hasSameSlotConflict = keys.some((k) => busyKeysInSlot.has(k))
            if (hasSameSlotConflict) return false

            const tooSoon = keys.some((k) => {
              const prevSlot = lastPlayedSlotByKey.get(k)
              return prevSlot !== undefined && slotIdx - prevSlot <= restGap
            })
            return !tooSoon
          })

          let backToBackFlag = false

          if (chosenIdx === -1) {
            chosenIdx = pending.findIndex((item) => {
              if (
                !canScheduleItemInSlot(
                  item,
                  slotIdx,
                  prelimCategoriesInSlot,
                  playoffCategoriesInSlot
                )
              ) {
                return false
              }
              const keys = item.participantKeys || []
              return !keys.some((k) => busyKeysInSlot.has(k))
            })
            if (chosenIdx !== -1) {
              backToBackFlag = true
            }
          }

          if (chosenIdx !== -1) {
            const [picked] = pending.splice(chosenIdx, 1)
            const keys = picked.participantKeys || []
            for (const k of keys) {
              busyKeysInSlot.add(k)
              lastPlayedSlotByKey.set(k, slotIdx)
            }

            if (picked.stageCode === 'PRELIM') {
              prelimCategoriesInSlot.add(picked.eventCategory)
              const prevLast = lastPrelimSlotByCategory.get(picked.eventCategory)
              if (prevLast === undefined || slotIdx > prevLast) {
                lastPrelimSlotByCategory.set(picked.eventCategory, slotIdx)
              }
            } else if (picked.stageCode === 'PLAYOFF') {
              playoffCategoriesInSlot.add(picked.eventCategory)
              const roundKey = `${picked.eventCategory}::round_${picked.roundCode || 1}`
              const prevRoundLast = lastPlayoffRoundSlotMap.get(roundKey)
              if (prevRoundLast === undefined || slotIdx > prevRoundLast) {
                lastPlayoffRoundSlotMap.set(roundKey, slotIdx)
              }
            }

            if (backToBackFlag) backToBackWarningCount++
            if (picked.isFinishedMatch) finishedMatchCount++

            cells[c] = {
              ...picked,
              isBackToBack: backToBackFlag
            }
          } else {
            byeSlotCount++
          }
        }

        const startM = baseMins + slotIdx * slotStep
        const endM = startM + duration
        const hasPlayoffInRow = cells.some((c) => c && c.stageCode === 'PLAYOFF')
        rows.push({
          slotIndex: slotIdx + 1,
          timeRange: `${formatMinutesToClock(startM)} - ${formatMinutesToClock(endM)}`,
          hasPlayoffInRow,
          cells
        })
        slotIdx++
      }

      return {
        rows,
        backToBackWarningCount,
        byeSlotCount,
        finishedMatchCount
      }
})

const activeReadOnlyRows = computed(() => {
      if (loadedSavedSnapshot.value?.rows?.length) {
        return loadedSavedSnapshot.value.rows
      }
      if (
        selectedCategoryFilter.value !== 'ALL' &&
        fallbackAllSnapshot.value?.rows?.length
      ) {
        const extracted = extractCategoryRowsFromSnapshot(
          fallbackAllSnapshot.value,
          selectedCategoryFilter.value
        )
        if (extracted) return extracted
      }
      return null
})

const timetableResult = computed(() => {
      if (props.readOnlySchedule && activeReadOnlyRows.value) {
        const rawRows = activeReadOnlyRows.value
        let backToBackWarningCount = 0
        let byeSlotCount = 0
        let finishedMatchCount = 0

        const enrichedRows = rawRows.map((r, rIdx) => {
          const cells = Array.isArray(r.cells) ? r.cells : []
          const enrichedCells = cells.map((cell) => {
            if (!cell) {
              byeSlotCount++
              return null
            }
            const historyStatus = evaluateMatchHistoryStatus(
              cell,
              cell.eventCategory
            )
            if (cell.isBackToBack) backToBackWarningCount++
            if (historyStatus.isFinishedMatch) finishedMatchCount++
            return {
              ...cell,
              isFinishedMatch: historyStatus.isFinishedMatch,
              hasFinishedPlayer: historyStatus.hasFinishedPlayer
            }
          })

          return {
            ...r,
            slotIndex: r.slotIndex || rIdx + 1,
            hasPlayoffInRow: enrichedCells.some((c) => c && c.stageCode === 'PLAYOFF'),
            cells: enrichedCells
          }
        })

        return {
          rows: enrichedRows,
          backToBackWarningCount,
          byeSlotCount,
          finishedMatchCount
        }
      }

      return computedTimetableResult.value
})

const timetableRows = computed(() => timetableResult.value.rows)

const totalScheduledCount = computed(() => {
      return timetableRows.value.reduce(
        (sum, r) => sum + r.cells.filter(Boolean).length,
        0
      )
})

const playoffScheduledCount = computed(() => {
      return timetableRows.value.reduce(
        (sum, r) =>
          sum + r.cells.filter((c) => c && c.stageCode === 'PLAYOFF').length,
        0
      )
})

const applySnapshotToState = (snap, sourceLabel) => {
      loadedSavedSnapshot.value = snap
      timetableCourtCount.value = snap.courtCount
      startTimeStr.value = snap.startTime
      matchDurationMin.value = snap.matchDurationMin
      bufferMin.value = snap.bufferMin
      restSlotsRequired.value = snap.restSlotsRequired
      savedSnapshotMeta.value = {
        updatedAt: snap.updatedAtLabel || '已儲存',
        source: sourceLabel
      }
}

const fetchSingleSnapshotByKey = async (key) => {
      try {
        const res = await fetch(
          `${apiBaseUrl}/api/matches/timetables?timetableKey=${encodeURIComponent(key)}`
        )
        if (res.ok) {
          const data = await res.json()
          const snap = normalizeSnapshot(data)
          if (snap) return { snap, source: 'Neon 資料庫' }
        }
      } catch (err) {
        console.warn(`查詢時間表 (${key}) 失敗，改查本機快取:`, err)
      }

      const localMap = readLocalTimetables()
      const localSnap = normalizeSnapshot(localMap[key])
      if (localSnap) return { snap: localSnap, source: '本機快取' }
      return null
}

const loadSavedTimetableFromDb = async () => {
      const key = getTimetableKey(selectedCategoryFilter.value)
      isLoadingSaved.value = true
      saveBanner.value = ''
      savedSnapshotMeta.value = null
      loadedSavedSnapshot.value = null
      fallbackAllSnapshot.value = null

      try {
        const exactMatch = await fetchSingleSnapshotByKey(key)
        if (exactMatch) {
          applySnapshotToState(exactMatch.snap, exactMatch.source)
          return
        }

        if (props.readOnlySchedule && key !== 'ALL') {
          const allMatch = await fetchSingleSnapshotByKey('ALL')
          if (allMatch) {
            fallbackAllSnapshot.value = allMatch.snap
            timetableCourtCount.value = allMatch.snap.courtCount
            startTimeStr.value = allMatch.snap.startTime
            matchDurationMin.value = allMatch.snap.matchDurationMin
            bufferMin.value = allMatch.snap.bufferMin
            restSlotsRequired.value = allMatch.snap.restSlotsRequired
            const hasExtracted = Boolean(
              extractCategoryRowsFromSnapshot(
                allMatch.snap,
                selectedCategoryFilter.value
              )
            )
            if (hasExtracted) {
              savedSnapshotMeta.value = {
                updatedAt: allMatch.snap.updatedAtLabel || '已儲存',
                source: `${allMatch.source}（依總表原時段抽取）`
              }
              return
            }
          }
        }

        if (!props.readOnlySchedule && props.defaultCourtCount) {
          timetableCourtCount.value = props.defaultCourtCount
        }
      } finally {
        isLoadingSaved.value = false
      }
}

watch(
      () => [
        props.open,
        selectedCategoryFilter.value,
        props.readOnlySchedule,
        props.syncNonce
      ],
      ([isOpen]) => {
        if (isOpen) {
          loadSavedTimetableFromDb()
        } else {
          saveBanner.value = ''
        }
      }
)

const saveTimetableToDb = async () => {
      if (props.readOnlySchedule || !timetableRows.value.length || isSaving.value) {
        return
      }
      isSaving.value = true
      saveBanner.value = ''

      const key = getTimetableKey(selectedCategoryFilter.value)
      const nowLabel = new Date().toLocaleString('zh-TW', { hour12: false })

      const payload = {
        timetableKey: key,
        categoryFilter: selectedCategoryFilter.value,
        courtCount: Number(timetableCourtCount.value) || 4,
        startTime: startTimeStr.value || '09:00',
        matchDurationMin: Number(matchDurationMin.value) || 25,
        bufferMin: Number(bufferMin.value) || 0,
        restSlotsRequired: Number(restSlotsRequired.value) || 0,
        settings: {
          courtCount: Number(timetableCourtCount.value) || 4,
          startTime: startTimeStr.value || '09:00',
          matchDurationMin: Number(matchDurationMin.value) || 25,
          bufferMin: Number(bufferMin.value) || 0,
          restSlotsRequired: Number(restSlotsRequired.value) || 0,
          categoryFilter: selectedCategoryFilter.value
        },
        rows: timetableRows.value,
        summary: {
          categoryCount: drawnCategories.value.length,
          totalScheduledCount: totalScheduledCount.value,
          playoffScheduledCount: playoffScheduledCount.value,
          totalSlots: timetableRows.value.length,
          byeSlotCount: timetableResult.value.byeSlotCount,
          backToBackWarningCount: timetableResult.value.backToBackWarningCount
        },
        updatedAt: nowLabel
      }

      writeLocalTimetable(key, payload)

      try {
        const res = await fetch(`${apiBaseUrl}/api/matches/timetables`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        })

        if (!res.ok) {
          const errText = await res.text()
          throw new Error(errText || `HTTP ${res.status}`)
        }

        const dbData = await res.json().catch(() => null)
        const savedTime =
          dbData?.updatedAt || dbData?.UpdatedAt
            ? new Date(dbData.updatedAt || dbData.UpdatedAt).toLocaleString(
                'zh-TW',
                { hour12: false }
              )
            : nowLabel

        savedSnapshotMeta.value = {
          updatedAt: savedTime,
          source: 'Neon 資料庫'
        }
        saveBannerType.value = 'success'
        saveBanner.value = `✅ 已將時間表（${
          selectedCategoryFilter.value === 'ALL'
            ? '全部組別'
            : selectedCategoryFilter.value
        }，共 ${timetableRows.value.length} 時段）存入 Neon 資料庫。`
        emit('saved', payload)
      } catch (err) {
        console.error('儲存時間表至 Neon 失敗:', err)
        savedSnapshotMeta.value = {
          updatedAt: nowLabel,
          source: '本機快取'
        }
        saveBannerType.value = 'warn'
        saveBanner.value = `⚠️ 已存於本機快取，但寫入 Neon 後端失敗：${err.message}`
      } finally {
        isSaving.value = false
      }
}

const isCellLocked = (cell) => {
      return Boolean(cell?.isFinishedMatch)
}

const handleDispatchToAssignedCourt = (cell, col) => {
      if (isCellLocked(cell)) return
      const fallbackCourtId = props.courts?.[0]?.courtId || col.courtId
      const targetId = props.courts?.some((c) => c.courtId === col.courtId)
        ? col.courtId
        : fallbackCourtId
      emit('dispatch-to-court', cell, targetId)
}

const handleAddToQueue = (cell) => {
      if (isCellLocked(cell)) return
      emit('add-to-queue', cell)
}

const wrapTextLines = (ctx, text, maxWidth) => {
      const str = String(text || '').trim()
      if (!str) return []
      const lines = []
      let current = ''
      for (const ch of str) {
        const test = current + ch
        if (ctx.measureText(test).width > maxWidth && current.length > 0) {
          lines.push(current)
          current = ch
        } else {
          current = test
        }
      }
      if (current) lines.push(current)
      return lines
}

const exportTimetableImage = () => {
      if (!timetableRows.value.length || isExportingImage.value) return
      isExportingImage.value = true

      try {
        const cols = courtHeaders.value
        const rows = timetableRows.value
        const dpr = 2
        const padX = 28
        const padTop = 28
        const headerHeight = 82
        const tableHeadHeight = 42
        const minRowHeight = 96
        const timeColWidth = 148
        const courtColWidth = 230
        const totalWidth = padX * 2 + timeColWidth + courtColWidth * cols.length

        const measureCanvas = document.createElement('canvas')
        const mCtx = measureCanvas.getContext('2d')
        mCtx.font = 'bold 13px sans-serif'

        const rowHeights = rows.map((r) => {
          let maxNeeded = minRowHeight
          for (const cell of r.cells) {
            if (!cell) continue
            const pairText = `${cell.teamA} VS ${cell.teamB}`
            const pairLines = wrapTextLines(mCtx, pairText, courtColWidth - 24)
            const stageTag = cell.stageCode === 'PLAYOFF' ? '【複賽】' : ''
            const metaLines = wrapTextLines(
              mCtx,
              `${stageTag}${cell.eventCategory} · ${cell.poolName}`,
              courtColWidth - 24
            )
            const needed = 22 + metaLines.length * 17 + pairLines.length * 19 + 18
            if (needed > maxNeeded) maxNeeded = needed
          }
          return maxNeeded
        })

        const totalTableHeight =
          tableHeadHeight + rowHeights.reduce((a, b) => a + b, 0)
        const footerHeight = 40
        const totalHeight =
          padTop * 2 + headerHeight + totalTableHeight + footerHeight

        const canvas = document.createElement('canvas')
        canvas.width = totalWidth * dpr
        canvas.height = totalHeight * dpr
        const ctx = canvas.getContext('2d')
        ctx.scale(dpr, dpr)

        ctx.fillStyle = '#f8fafc'
        ctx.fillRect(0, 0, totalWidth, totalHeight)

        ctx.fillStyle = '#0f172a'
        ctx.font = 'bold 22px sans-serif'
        ctx.fillText(
          '📅 大會賽程時間表（預賽循環 ＋ 複賽順排）',
          padX,
          padTop + 24
        )

        const catLabel =
          selectedCategoryFilter.value === 'ALL'
            ? '全部組別'
            : selectedCategoryFilter.value
        ctx.fillStyle = '#475569'
        ctx.font = '13px sans-serif'
        ctx.fillText(
          `組別：${catLabel} ｜ 場地數：${cols.length} 場 ｜ 開賽時間：${startTimeStr.value} ｜ 每場 ${matchDurationMin.value} 分鐘（緩衝 ${bufferMin.value} 分鐘，同隊間隔至少 ${restSlotsRequired.value} 格）`,
          padX,
          padTop + 50
        )

        const tableTop = padTop + headerHeight
        const tableLeft = padX

        ctx.fillStyle = '#ffffff'
        ctx.fillRect(tableLeft, tableTop, totalWidth - padX * 2, totalTableHeight)

        ctx.fillStyle = '#e2e8f0'
        ctx.fillRect(
          tableLeft,
          tableTop,
          totalWidth - padX * 2,
          tableHeadHeight
        )

        ctx.strokeStyle = '#cbd5e1'
        ctx.lineWidth = 1

        ctx.fillStyle = '#0f172a'
        ctx.font = 'bold 13px sans-serif'
        ctx.fillText('時段', tableLeft + 14, tableTop + 26)

        cols.forEach((c, idx) => {
          const x = tableLeft + timeColWidth + idx * courtColWidth
          ctx.beginPath()
          ctx.moveTo(x, tableTop)
          ctx.lineTo(x, tableTop + totalTableHeight)
          ctx.stroke()

          ctx.fillStyle = '#0f172a'
          ctx.font = 'bold 13px sans-serif'
          ctx.fillText(c.label, x + 12, tableTop + 26)
        })

        ctx.strokeRect(
          tableLeft,
          tableTop,
          totalWidth - padX * 2,
          totalTableHeight
        )

        let currentY = tableTop + tableHeadHeight
        rows.forEach((row, rIdx) => {
          const h = rowHeights[rIdx]

          ctx.beginPath()
          ctx.moveTo(tableLeft, currentY)
          ctx.lineTo(tableLeft + totalWidth - padX * 2, currentY)
          ctx.stroke()

          ctx.fillStyle = row.hasPlayoffInRow ? '#f5f3ff' : '#f8fafc'
          ctx.fillRect(tableLeft + 1, currentY + 1, timeColWidth - 2, h - 1)

          ctx.fillStyle = row.hasPlayoffInRow ? '#5b21b6' : '#0f172a'
          ctx.font = 'bold 12px sans-serif'
          ctx.fillText(
            `第 ${row.slotIndex} 格${row.hasPlayoffInRow ? ' [複賽]' : ''}`,
            tableLeft + 12,
            currentY + 22
          )
          ctx.fillStyle = '#334155'
          ctx.font = '12px monospace'
          ctx.fillText(row.timeRange, tableLeft + 12, currentY + 42)

          row.cells.forEach((cell, cIdx) => {
            const x = tableLeft + timeColWidth + cIdx * courtColWidth
            ctx.beginPath()
            ctx.moveTo(x, currentY)
            ctx.lineTo(x, currentY + h)
            ctx.stroke()

            if (!cell) {
              ctx.fillStyle = '#94a3b8'
              ctx.font = '12px sans-serif'
              ctx.fillText('— 空檔 / 輪空 —', x + 14, currentY + 34)
              return
            }

            const isPlayoff = cell.stageCode === 'PLAYOFF'
            ctx.fillStyle = cell.isFinishedMatch
              ? '#f1f5f9'
              : isPlayoff
                ? '#faf5ff'
                : '#eff6ff'
            ctx.fillRect(x + 6, currentY + 6, courtColWidth - 12, h - 12)

            ctx.strokeStyle = cell.isFinishedMatch
              ? '#cbd5e1'
              : isPlayoff
                ? '#c4b5fd'
                : '#bfdbfe'
            ctx.strokeRect(x + 6, currentY + 6, courtColWidth - 12, h - 12)
            ctx.strokeStyle = '#cbd5e1'

            ctx.fillStyle = isPlayoff ? '#6d28d9' : '#1d4ed8'
            ctx.font = 'bold 11px sans-serif'
            const tagPrefix = isPlayoff ? '🏅複賽・' : ''
            const metaLines = wrapTextLines(
              ctx,
              `${tagPrefix}${cell.eventCategory} · ${cell.poolName}`,
              courtColWidth - 28
            )
            let textY = currentY + 22
            for (const ml of metaLines) {
              ctx.fillText(ml, x + 14, textY)
              textY += 15
            }

            ctx.fillStyle = cell.isFinishedMatch ? '#64748b' : '#0f172a'
            ctx.font = 'bold 13px sans-serif'
            const pairLines = wrapTextLines(
              ctx,
              `${cell.teamA} VS ${cell.teamB}`,
              courtColWidth - 28
            )
            for (const pl of pairLines) {
              ctx.fillText(pl, x + 14, textY + 2)
              textY += 18
            }
          })

          currentY += h
        })

        ctx.fillStyle = '#64748b'
        ctx.font = '11px sans-serif'
        ctx.fillText(
          `匯出時間：${new Date().toLocaleString('zh-TW', {
            hour12: false
          })} ｜ 總場次：${totalScheduledCount.value} 場（含複賽 ${
            playoffScheduledCount.value
          } 場）`,
          padX,
          totalHeight - 14
        )

        const link = document.createElement('a')
        const safeCat = catLabel.replace(/[\\/:*?"<>|]/g, '_')
        link.download = `賽程時間表_${safeCat}_${startTimeStr.value.replace(
          ':',
          ''
        )}.png`
        link.href = canvas.toDataURL('image/png')
        link.click()
      } catch (err) {
        console.error('匯出賽程時間表圖片失敗:', err)
        alert('匯出圖片失敗，請稍後再試。')
      } finally {
        isExportingImage.value = false
      }
}
</script>

<template>
    <Teleport to="body">
        <div v-if="open" class="timetable-backdrop" @click.self="emit('close')">
            <div class="timetable-modal"
                 role="dialog"
                 aria-modal="true"
                 aria-label="賽程時間表">
                <header class="modal-header">
                    <div>
                        <h2>📅 大會賽程時間表</h2>
                        <p>
                            <template v-if="readOnlySchedule">
                                檢視與派發已儲存的賽程時間表（含複賽最新名單，不在此重新排程）
                            </template>
                            <template v-else>
                                依各組預賽循環與複賽輪次自動錯開同隊與同組複賽，並可儲存至資料庫或匯出圖片
                            </template>
                        </p>
                    </div>
                    <div class="header-btns">
                        <button v-if="!readOnlySchedule"
                                @click="saveTimetableToDb"
                                :disabled="!timetableRows.length || isSaving"
                                class="btn-save-db"
                                type="button">
                            {{ isSaving ? '💾 儲存中...' : '💾 儲存時間表至資料庫' }}
                        </button>
                        <button @click="exportTimetableImage"
                                :disabled="!timetableRows.length || isExportingImage"
                                class="btn-export"
                                type="button">
                            {{ isExportingImage ? '⏳ 產生圖片中...' : '🖼️ 匯出時間表圖片 (PNG)' }}
                        </button>
                        <button @click="emit('close')" class="btn-close" type="button">
                            ✕ 關閉
                        </button>
                    </div>
                </header>

                <div v-if="savedSnapshotMeta" class="saved-meta-bar">
                    <span>
                        📌 目前顯示儲存版時間表（來源：<strong>{{ savedSnapshotMeta.source }}</strong>，更新時間：<strong>{{ savedSnapshotMeta.updatedAt }}</strong>）
                    </span>
                </div>

                <div v-if="saveBanner" class="save-banner" :class="saveBannerType">
                    {{ saveBanner }}
                </div>

                <section class="settings-bar">
                    <div class="setting-item">
                        <label for="tt-cat">顯示組別</label>
                        <select id="tt-cat" v-model="selectedCategoryFilter" class="tt-input">
                            <option value="ALL">全部組別（{{ drawnCategories.length }} 組）</option>
                            <option v-for="cat in drawnCategories" :key="cat" :value="cat">
                                {{ cat }}
                            </option>
                        </select>
                    </div>

                    <div class="setting-item">
                        <label for="tt-courts">並行場地數</label>
                        <select id="tt-courts"
                                v-model.number="timetableCourtCount"
                                :disabled="readOnlySchedule"
                                class="tt-input">
                            <option v-for="n in 8" :key="n" :value="n">{{ n }} 個場地</option>
                        </select>
                    </div>

                    <div class="setting-item">
                        <label for="tt-start">開賽時間</label>
                        <input id="tt-start"
                               v-model="startTimeStr"
                               :disabled="readOnlySchedule"
                               type="time"
                               class="tt-input" />
                    </div>

                    <div class="setting-item">
                        <label for="tt-dur">每場時間（分）</label>
                        <input id="tt-dur"
                               v-model.number="matchDurationMin"
                               :disabled="readOnlySchedule"
                               type="number"
                               min="5"
                               max="180"
                               class="tt-input narrow" />
                    </div>

                    <div class="setting-item">
                        <label for="tt-buf">場地緩衝（分）</label>
                        <input id="tt-buf"
                               v-model.number="bufferMin"
                               :disabled="readOnlySchedule"
                               type="number"
                               min="0"
                               max="60"
                               class="tt-input narrow" />
                    </div>

                    <div class="setting-item">
                        <label for="tt-rest">同隊最少間隔（格）</label>
                        <input id="tt-rest"
                               v-model.number="restSlotsRequired"
                               :disabled="readOnlySchedule"
                               type="number"
                               min="0"
                               max="10"
                               class="tt-input narrow" />
                    </div>
                </section>

                <section class="summary-strip">
                    <span>
                        已排場次：<strong>{{ totalScheduledCount }}</strong> 場（含複賽
                        <strong>{{ playoffScheduledCount }}</strong> 場）
                    </span>
                    <span>
                        總時段數：<strong>{{ timetableRows.length }}</strong> 格
                    </span>
                    <span v-if="timetableResult.finishedMatchCount > 0" class="info-pill">
                        已完賽鎖定：<strong>{{ timetableResult.finishedMatchCount }}</strong> 場
                    </span>
                    <span v-if="timetableResult.byeSlotCount > 0" class="info-pill">
                        輪空/間隔保留格：<strong>{{ timetableResult.byeSlotCount }}</strong> 格
                    </span>
                    <span v-if="timetableResult.backToBackWarningCount > 0" class="warn-pill">
                        ⚠️ 連續排賽提醒：<strong>{{ timetableResult.backToBackWarningCount }}</strong> 場
                    </span>
                </section>

                <div v-if="isLoadingSaved && readOnlySchedule" class="empty-timetable">
                    正在載入已儲存的時間表...
                </div>

                <div v-else-if="timetableRows.length === 0" class="empty-timetable">
                    目前尚無可排程的抽籤對戰資料。請先至「賽程分組與抽籤設定」完成分組抽籤。
                </div>

                <div v-else class="timetable-scroll">
                    <table class="timetable-table">
                        <thead>
                            <tr>
                                <th class="time-col-head">時段</th>
                                <th v-for="col in courtHeaders"
                                    :key="col.courtId"
                                    class="court-col-head">
                                    {{ col.label }}
                                </th>
                            </tr>
                        </thead>
                        <tbody>
                            <tr v-for="row in timetableRows"
                                :key="row.slotIndex"
                                :class="{ 'playoff-row-highlight': row.hasPlayoffInRow }">
                                <td class="time-cell">
                                    <div class="slot-badge">
                                        第 {{ row.slotIndex }} 格
                                        <span v-if="row.hasPlayoffInRow" class="row-playoff-tag">複賽</span>
                                    </div>
                                    <div class="clock-range">{{ row.timeRange }}</div>
                                </td>

                                <td v-for="(cell, cIdx) in row.cells"
                                    :key="`${row.slotIndex}_${courtHeaders[cIdx].courtId}`"
                                    class="match-cell">
                                    <div v-if="!cell" class="empty-slot">
                                        <span>— 空檔 / 輪空 —</span>
                                    </div>

                                    <div v-else
                                         class="slot-card"
                                         :class="{
                      'is-playoff':
                        cell.stageCode === 'PLAYOFF' && !cell.isFinishedMatch,
                      'is-b2b': cell.isBackToBack && !cell.isFinishedMatch,
                      'is-finished-locked': cell.isFinishedMatch
                    }">
                                        <div class="slot-card-top">
                                            <span class="cat-tag"
                                                  :class="{ 'playoff-cat-tag': cell.stageCode === 'PLAYOFF' }">
                                                <template v-if="cell.stageCode === 'PLAYOFF'">
                                                    🏅複賽・
                                                </template>
                                                {{ cell.eventCategory }}
                                            </span>
                                            <span class="pool-tag">{{ cell.poolName }}</span>
                                        </div>

                                        <div class="slot-teams">
                                            <strong>{{ cell.teamA }}</strong>
                                            <span class="vs">VS</span>
                                            <strong>{{ cell.teamB }}</strong>
                                        </div>

                                        <div v-if="cell.isFinishedMatch" class="finished-lock-note">
                                            🔒 已完賽（已鎖定，不可重複排場）
                                        </div>
                                        <div v-else-if="cell.isBackToBack" class="b2b-note">
                                            ⚠️ 隊伍間隔較近
                                        </div>

                                        <div v-if="allowDispatch" class="slot-actions">
                                            <button @click="handleDispatchToAssignedCourt(cell, courtHeaders[cIdx])"
                                                    :disabled="isCellLocked(cell)"
                                                    class="btn-mini-go"
                                                    type="button">
                                                {{
                          isCellLocked(cell)
                            ? '已完賽鎖定'
                            : `⚡ 帶入 ${courtHeaders[cIdx].shortLabel}`
                                                }}
                                            </button>
                                            <button @click="handleAddToQueue(cell)"
                                                    :disabled="isCellLocked(cell)"
                                                    class="btn-mini-q"
                                                    type="button">
                                                +等待區
                                            </button>
                                        </div>
                                    </div>
                                </td>
                            </tr>
                        </tbody>
                    </table>
                </div>
            </div>
        </div>
    </Teleport>
</template>

<style scoped>
    .timetable-backdrop {
        position: fixed;
        inset: 0;
        background: rgba(15, 23, 42, 0.6);
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 20px;
        z-index: 9999;
    }

    .timetable-modal {
        background: #ffffff;
        width: 100%;
        max-width: 1240px;
        max-height: 90vh;
        border-radius: 14px;
        padding: 20px 22px;
        display: flex;
        flex-direction: column;
        gap: 12px;
        box-shadow: 0 20px 50px rgba(0, 0, 0, 0.25);
        color: #0f172a;
        font-family: sans-serif;
    }

    .modal-header {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        gap: 12px;
        flex-wrap: wrap;
        border-bottom: 1px solid #e2e8f0;
        padding-bottom: 12px;
    }

        .modal-header h2 {
            margin: 0 0 4px 0;
            font-size: 20px;
        }

        .modal-header p {
            margin: 0;
            font-size: 13px;
            color: #64748b;
        }

    .header-btns {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
    }

    .btn-save-db {
        background: #2563eb;
        color: #ffffff;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .btn-save-db:hover:not(:disabled) {
            background: #1d4ed8;
        }

        .btn-save-db:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }

    .btn-export {
        background: #0f766e;
        color: #ffffff;
        border: none;
        padding: 8px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .btn-export:hover:not(:disabled) {
            background: #0d9488;
        }

        .btn-export:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }

    .btn-close {
        background: #f1f5f9;
        color: #334155;
        border: 1px solid #cbd5e1;
        padding: 8px 12px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .saved-meta-bar {
        background: #eff6ff;
        border: 1px solid #bfdbfe;
        color: #1e3a8a;
        padding: 7px 12px;
        border-radius: 8px;
        font-size: 12px;
    }

    .save-banner {
        padding: 9px 14px;
        border-radius: 8px;
        font-size: 13px;
        font-weight: bold;
    }

        .save-banner.success {
            background: #dcfce7;
            color: #166534;
            border: 1px solid #86efac;
        }

        .save-banner.warn {
            background: #fef3c7;
            color: #92400e;
            border: 1px solid #fcd34d;
        }

    .settings-bar {
        display: flex;
        flex-wrap: wrap;
        gap: 12px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        padding: 12px 14px;
        border-radius: 10px;
    }

    .setting-item {
        display: flex;
        flex-direction: column;
        gap: 4px;
    }

        .setting-item label {
            font-size: 11px;
            font-weight: bold;
            color: #475569;
        }

    .tt-input {
        padding: 6px 9px;
        border: 1px solid #cbd5e1;
        border-radius: 6px;
        font-size: 13px;
        background: #ffffff;
    }

        .tt-input:disabled {
            background: #f1f5f9;
            color: #475569;
            cursor: not-allowed;
        }

        .tt-input.narrow {
            width: 84px;
        }

    .summary-strip {
        display: flex;
        flex-wrap: wrap;
        gap: 14px;
        align-items: center;
        font-size: 13px;
        color: #334155;
    }

    .info-pill {
        background: #e0f2fe;
        color: #0369a1;
        padding: 3px 9px;
        border-radius: 999px;
        font-size: 12px;
    }

    .warn-pill {
        background: #fef3c7;
        color: #b45309;
        padding: 3px 9px;
        border-radius: 999px;
        font-size: 12px;
    }

    .empty-timetable {
        padding: 36px;
        text-align: center;
        color: #64748b;
        background: #f8fafc;
        border: 1px dashed #cbd5e1;
        border-radius: 10px;
    }

    .timetable-scroll {
        overflow: auto;
        border: 1px solid #cbd5e1;
        border-radius: 10px;
        flex: 1;
    }

    .timetable-table {
        width: 100%;
        border-collapse: collapse;
        min-width: 760px;
        font-size: 13px;
    }

        .timetable-table th {
            position: sticky;
            top: 0;
            background: #e2e8f0;
            color: #0f172a;
            padding: 10px;
            border: 1px solid #cbd5e1;
            text-align: left;
            z-index: 2;
        }

    .time-col-head {
        width: 135px;
    }

    .court-col-head {
        min-width: 190px;
    }

    .playoff-row-highlight {
        background: #fcfaff;
    }

    .time-cell {
        background: #f8fafc;
        border: 1px solid #cbd5e1;
        padding: 10px;
        vertical-align: top;
    }

    .slot-badge {
        font-weight: bold;
        font-size: 12px;
        color: #1e293b;
        margin-bottom: 4px;
        display: flex;
        align-items: center;
        gap: 5px;
        flex-wrap: wrap;
    }

    .row-playoff-tag {
        background: #ede9fe;
        color: #5b21b6;
        font-size: 10px;
        padding: 1px 6px;
        border-radius: 999px;
    }

    .clock-range {
        font-family: monospace;
        font-size: 12px;
        color: #475569;
    }

    .match-cell {
        border: 1px solid #cbd5e1;
        padding: 8px;
        vertical-align: top;
        background: #ffffff;
    }

    .empty-slot {
        height: 100%;
        min-height: 74px;
        display: flex;
        align-items: center;
        justify-content: center;
        color: #94a3b8;
        font-size: 12px;
        background: #f8fafc;
        border-radius: 6px;
    }

    .slot-card {
        background: #eff6ff;
        border: 1px solid #bfdbfe;
        border-radius: 8px;
        padding: 8px;
        display: flex;
        flex-direction: column;
        gap: 6px;
    }

        .slot-card.is-playoff {
            background: #faf5ff;
            border-color: #c4b5fd;
        }

        .slot-card.is-b2b {
            background: #fffbeb;
            border-color: #fcd34d;
        }

        .slot-card.is-finished-locked {
            background: #f1f5f9;
            border-color: #cbd5e1;
            opacity: 0.72;
        }

    .slot-card-top {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 4px;
        flex-wrap: wrap;
    }

    .cat-tag {
        background: #dbeafe;
        color: #1d4ed8;
        padding: 1px 6px;
        border-radius: 4px;
        font-size: 11px;
        font-weight: bold;
    }

    .playoff-cat-tag {
        background: #ede9fe;
        color: #5b21b6;
    }

    .pool-tag {
        font-size: 11px;
        color: #475569;
        font-weight: bold;
    }

    .slot-teams {
        font-size: 13px;
        line-height: 1.35;
        color: #0f172a;
        word-break: break-word;
    }

    .vs {
        color: #ef4444;
        font-size: 11px;
        font-weight: bold;
        margin: 0 3px;
    }

    .finished-lock-note {
        font-size: 11px;
        color: #475569;
        font-weight: bold;
    }

    .b2b-note {
        font-size: 11px;
        color: #b45309;
        font-weight: bold;
    }

    .slot-actions {
        display: flex;
        gap: 4px;
        flex-wrap: wrap;
        margin-top: 2px;
    }

    .btn-mini-go {
        background: #16a34a;
        color: #ffffff;
        border: none;
        padding: 4px 7px;
        border-radius: 5px;
        font-size: 11px;
        font-weight: bold;
        cursor: pointer;
        flex: 1;
    }

        .btn-mini-go:hover:not(:disabled) {
            background: #15803d;
        }

        .btn-mini-go:disabled {
            background: #94a3b8;
            cursor: not-allowed;
        }

    .btn-mini-q {
        background: #ffffff;
        color: #334155;
        border: 1px solid #cbd5e1;
        padding: 4px 6px;
        border-radius: 5px;
        font-size: 11px;
        font-weight: bold;
        cursor: pointer;
    }

        .btn-mini-q:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }
</style>