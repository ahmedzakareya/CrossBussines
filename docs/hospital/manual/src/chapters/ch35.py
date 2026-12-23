ID = 'remoteexam'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الرابع والثلاثون', 'CHAPTER THIRTY-FOUR', 'Chapter 34'
AR_TITLE, EN_TITLE = 'الفحص عن بُعد: الاستشاري يرى المريض وأجهزته', 'The remote exam: the consultant sees the patient and the devices'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل الرابع والثلاثون · الفحص عن بُعد', 'Chapter 34 · The remote exam'
AR_PATH = 'الطريق: <b>العيادات ← الاستشاريون من الخارج</b> ثم زر <b>بدء كشف عن بُعد</b>، وللاستشاري بوابته الخاصة'
EN_PATH = 'The way: <b>Clinics › External consultants</b>, then the <b>Start a remote exam</b> button; the consultant joins from their own portal'
AR = '''
  <p class="open"><span class="w">في</span> <span class="xref" data-ref="extconsult">الفصل الحادي والثلاثين</span> شُورك ملف المريض مع استشاري في الخارج ليقرأه ويكتب رأيه. وهذا الفصل يكمل من هناك: يفحص الاستشاري المريض فحصًا حيًّا بالصورة والصوت، ويرى مع الكاميرا شاشات أجهزة الفحص وصوت السماعة الرقمية وموجات جهاز المراقبة، وتصل نتائج الأجهزة إلى ملف المريض في المستشفى ويقرؤها الاستشاري معها. والاتصال مباشر بين الطرفين، ولا يمر الفيديو بالخادم ولا يُحفظ.</p>
  <h3>بدء الفحص من المستشفى</h3>
  <p>من <b>العيادات ← الاستشاريون من الخارج</b>، تبويب <b>المرضى المشاركون</b>، يظهر لكل مشاركة سارية زر <b>بدء كشف عن بُعد</b>. ولا يظهر الزر لمشاركة انتهت أو أُنهيت، ولا لاستشاري موقوف.</p>
  <figure><img src="img/139-exam-shared-patients.png" alt=""><figcaption><span class="fn">الشكل 116</span>المرضى المشاركون: الفحص الجاري يظهر زره «الانضمام إلى الفحص».</figcaption></figure>
  <p>وعند الضغط يسأل النظام ويذكر المريض والاستشاري: «هل تريد بدء كشف عن بُعد للمريض خالد عبد الرحمن مع د. كلاوس فيبر؟ يستطيع الاستشاري الانضمام من بوابته.» وبعد التأكيد تُفتح غرفة الفحص، ويصير الزر في القائمة «الانضمام إلى الفحص» ما دام الفحص جاريًا.</p>
  <figure><img src="img/140-exam-start-confirm.png" alt=""><figcaption><span class="fn">الشكل 117</span>تأكيد بدء الفحص: يذكر المريض والاستشاري.</figcaption></figure>
  <h3>الاستشاري ينضم من بوابته</h3>
  <p>يدخل الاستشاري بوابته كما في <span class="xref" data-ref="extconsult">الفصل الحادي والثلاثين</span>، فيجد في <b>المرضى المشاركون معي</b> بجانب المريض زر <b>الانضمام إلى الفحص</b>. ولا يرى الزر إلا لمريض شورك معه ومشاركته سارية؛ فإذا انتهت المشاركة انتهى الفحص معها.</p>
  <figure><img src="img/141-exam-consultant-join.png" alt=""><figcaption><span class="fn">الشكل 118</span>بوابة الاستشاري: زر الانضمام إلى الفحص بجانب المريض.</figcaption></figure>
  <h3>غرفة الفحص وأجهزتها</h3>
  <p>في الغرفة صورة كبيرة للمصدر المختار، وتحتها صورة صغيرة لكل مصدر آخر يُكبَّر بالضغط عليه، وأعلاها حالة الاتصال. وفي جهة المستشفى بطاقة <b>أجهزة الفحص</b>، ولكل جهاز فيها طريقته:</p>
  <ul>
    <li><b>شاشة الجهاز</b>: زر <b>مشاركة الشاشة</b> يشارك شاشة الحاسوب المتصل بالجهاز، كجهاز تخطيط القلب أو الموجات فوق الصوتية.</li>
    <li><b>فيديو الجهاز</b>: مخرج الفيديو من الجهاز نفسه عبر بطاقة التقاط، ويظهر في المتصفح كأنه كاميرا، فيُختار من القائمة ثم يُضغط <b>إرسال</b>.</li>
    <li><b>السماعة الرقمية</b>: قناة صوت مستقلة، ومرشحات الصوت فيها مطفأة حتى لا تُقطع أصوات القلب والرئة.</li>
  </ul>
  <p>ويصل كل مصدر إلى الاستشاري صورةً أو صوتًا مستقلًّا بجانب كاميرا الغرفة. وفي الصورة شاشة الجهاز وكاميرا الغرفة والسماعة مرسلة، والاستشاري متصل.</p>
  <figure><img src="img/142-exam-room-devices.png" alt=""><figcaption><span class="fn">الشكل 119</span>غرفة الفحص في المستشفى: الاستشاري متصل، وشاشة الجهاز والسماعة مرسلة. (الصورة الخضراء من كاميرا الاختبار الوهمية.)</figcaption></figure>
  <p>وتنبيه ظاهر في الصورة: لم يُضبط في إعدادات الاتصال خادم ترحيل (TURN)، فقد لا يتصل استشاري من خارج شبكة المستشفى. ويضبطه فريق تقنية المعلومات من <b>التواصل ← إعدادات الاتصال</b>، ولا يظهر التنبيه بعد ضبطه.</p>
  <p>ويُنهي طبيبُ المستشفى الفحص للطرفين بالزر الأحمر بعد تأكيد، أما الاستشاري فيغادر فقط ولا يُنهيه. وينتهي الفحص وحده إذا انتهت مشاركة المريض.</p>
  <h3>أجهزة المحاكاة للعروض التوضيحية</h3>
  <p>حتى يُعرض الفحص بأجهزته دون جهاز حقيقي، تُضاف واجهة من <b>التشخيص ← واجهات الأجهزة</b> بزر <b>إضافة واجهة</b>، ويُشغَّل فيها مفتاح <b>جهاز محاكاة للعروض التوضيحية</b>. ويُختار نوعها: أجهزة مراقبة المرضى، أو نتائج المختبر، أو أجهزة تخطيط القلب.</p>
  <figure><img src="img/143-sim-new-interface.png" alt=""><figcaption><span class="fn">الشكل 120</span>إضافة واجهة شاشة مراقبة محاكاة، والمفتاح مشغَّل.</figcaption></figure>
  <p>فتظهر في غرفة الفحص بطاقة <b>أجهزة المحاكاة</b>، ولكل جهاز زر <b>إرسال قراءة</b>. ويسأل النظام قبل الإرسال: «هل تريد إرسال قراءة محاكاة لهذا المريض؟». والرسالة تمر بمسار الاستقبال نفسه الذي يمر به الجهاز الحقيقي:</p>
  <ul>
    <li><b>جهاز مراقبة السرير</b>: مجموعة علامات حيوية لسرير المريض، تنتظر اعتماد الممرضة كقراءة الجهاز الحقيقي. ويُرفض إن لم يكن المريض منوَّمًا.</li>
    <li><b>جهاز تحليل المختبر</b>: نتائج التحليل الذي ينتظر في المختبر بعد سحب عينته، وتبقى بانتظار الاعتماد.</li>
    <li><b>جهاز تخطيط القلب</b>: قياسات التخطيط المطلوب للمريض، ويبقى تقريره لطبيب القلب.</li>
  </ul>
  <figure><img src="img/144-sim-send-confirm.png" alt=""><figcaption><span class="fn">الشكل 121</span>تأكيد إرسال قراءة من جهاز محاكاة.</figcaption></figure>
  <p>وكل ما يرسله جهاز المحاكاة يُوسم «جهاز محاكاة» أينما ظهر. وتظهر النتائج للطرفين في بطاقة <b>النتائج أثناء هذا الفحص</b>: ما وصل من الأجهزة إلى ملف المريض منذ بدء الفحص.</p>
  <figure><img src="img/145-sim-consultant-results.png" alt=""><figcaption><span class="fn">الشكل 122</span>النتائج كما يراها الاستشاري في بوابته، وكل نتيجة موسومة بأنها من جهاز محاكاة.</figcaption></figure>
  <h3>جهاز المراقبة الحي</h3>
  <p>وفي الغرفة للطرفين بطاقة <b>المراقبة الحية</b>: موجات جهاز مراقبة المريض كما يرسمها الآن، أي تخطيط القلب (II) ومنحنى تأكسج الدم (Pleth) والتنفس (Resp)، وبجانبها النبض والأكسجين ومعدل التنفس. وترسل أجهزة المراقبة موجاتها على مسار العلامات الحيوية نفسه، والنظام يميز رسالة الموجات من رسالة القراءات. والموجات تُعرض مباشرة ولا تُحفظ في الملف، ولا تدخل قائمة القراءات التي تعتمدها الممرضة.</p>
  <figure><img src="img/146-wave-waiting.png" alt=""><figcaption><span class="fn">الشكل 123</span>المراقبة الحية قبل البث: «لا يبث أي جهاز مراقبة».</figcaption></figure>
  <p>وللعرض التوضيحي زر <b>البث من جهاز المراقبة المحاكي</b> في جهة المستشفى، ويظهر إذا كان جهاز مراقبة محاكٍ مضافًا. وبالضغط عليه تصير الحالة «يبث الآن» وتُرسم الموجات من اليسار إلى اليمين كما يرسمها الجهاز، وبالضغط على <b>أوقف البث</b> تعود الحالة بعد ثوانٍ إلى «لا يبث أي جهاز مراقبة».</p>
  <figure><img src="img/147-wave-live-hospital.png" alt=""><figcaption><span class="fn">الشكل 124</span>المراقبة الحية عند طبيب المستشفى أثناء البث.</figcaption></figure>
  <p>ويرى الاستشاري في بوابته الموجات نفسها في اللحظة نفسها، ما دام الفحص جاريًا ومشاركة المريض سارية.</p>
  <figure><img src="img/148-wave-live-consultant.png" alt=""><figcaption><span class="fn">الشكل 125</span>الموجات نفسها عند الاستشاري في بوابته.</figcaption></figure>
  <p>وفي التجربة لم تُضف أي قراءة إلى قائمة الممرضة أثناء البث، وسُجِّل في سجل الواجهة سطر واحد لكل بث يذكر أنه بدأ.</p>
  <h3>لقطات الفحص في ملف المريض</h3>
  <p>تُحفظ أثناء الفحص لقطة ثابتة من <b>شاشة الجهاز</b> أو من <b>فيديو الجهاز</b> في ملف المريض، في مدير الملفات. تُؤخذ اللقطة دائمًا في جهة المستشفى من المصدر نفسه وبحجمه الكامل، لا من الصورة المضغوطة التي تصل إلى الاستشاري. ولا تُؤخذ لقطة من كاميرا الغرفة، لأنها تُظهر المريض، وصورة المريض لها موافقتها ومسارها الخاص.</p>
  <p>في بطاقة <b>أجهزة الفحص</b> يظهر زر <b>لقطة</b> بجانب كل مصدر ما دام يُرسَل.</p>
  <figure><img src="img/155-snap-device-button.png" alt=""><figcaption><span class="fn">الشكل 126</span>فيديو الجهاز يُرسَل، وبجانبه زر «لقطة». (اسم الجهاز في القائمة هو اسم ملف الفيديو في متصفح الاختبار.)</figcaption></figure>
  <p>بالضغط على <b>لقطة</b> يسأل النظام: «حفظ لقطة من فيديو الجهاز في ملف المريض؟». وبعد <b>تأكيد</b> تُحفظ اللقطة وتظهر تحت <b>لقطات هذا الفحص</b>.</p>
  <figure><img src="img/156-snap-keep-confirm.png" alt=""><figcaption><span class="fn">الشكل 127</span>تأكيد حفظ لقطة من فيديو الجهاز.</figcaption></figure>
  <p>والاستشاري لا يحفظ شيئًا بنفسه، بل يطلب. إذا كانت الصورة الكبيرة عنده من الجهاز ظهر له زر <b>اطلب لقطة</b>.</p>
  <figure><img src="img/157-snap-consultant-ask.png" alt=""><figcaption><span class="fn">الشكل 128</span>عند الاستشاري: فيديو الجهاز بالحجم الكبير، وزر «اطلب لقطة». (صورة الموجات فوق الصوتية من جهاز محاكاة للاختبار.)</figcaption></figure>
  <p>وعند الطلب يسأل النظام طبيب المستشفى: «يطلب الاستشاري لقطة من فيديو الجهاز: هل تحفظها في ملف المريض؟». فالقرار للطبيب المعالج.</p>
  <figure><img src="img/158-snap-doctor-asked.png" alt=""><figcaption><span class="fn">الشكل 129</span>طلب الاستشاري كما يصل إلى طبيب المستشفى.</figcaption></figure>
  <p>يرى الطرفان لقطات الفحص بأصغر حجم فوق النتائج، وتُفتح كل لقطة بحجمها الكامل بالضغط عليها. والاستشاري يفتحها ما دامت مشاركة المريض سارية.</p>
  <figure><img src="img/159-snap-list.png" alt=""><figcaption><span class="fn">الشكل 130</span>«لقطات هذا الفحص» في جهة المستشفى.</figcaption></figure>
  <h3>السمّاعة المحاكاة</h3>
  <p>للعرض دون سمّاعة رقمية، في بطاقة <b>أجهزة المحاكاة</b> سطر <b>سمّاعة محاكاة</b>. يُولِّد متصفح المستشفى نبضة قلب واحدة بصوتيها الأول والثاني، ويكرّرها بنبض جهاز المراقبة المحاكي، أو 72 في الدقيقة إن لم يكن يبث، ويرسلها قناةً صوتية مستقلة كما تُرسَل السمّاعة الحقيقية. لا يُحفظ من هذا الصوت شيء في ملف المريض.</p>
  <figure><img src="img/190-simsteth-card.png" alt=""><figcaption><span class="fn">الشكل 131</span>بطاقة «أجهزة المحاكاة» وفيها سطر «سمّاعة محاكاة».</figcaption></figure>
  <p>بالضغط على <b>إرسال</b> يبدأ الصوت، ويصير الزر <b>إيقاف</b>.</p>
  <figure><img src="img/191-simsteth-sending.png" alt=""><figcaption><span class="fn">الشكل 132</span>السمّاعة المحاكاة تُرسَل، والزر صار «إيقاف».</figcaption></figure>
  <p>عند الاستشاري تظهر مربّعة مستقلة باسم <b>سمّاعة محاكاة</b> بجانب كاميرا الغرفة، ويُسمع منها صوت القلب. وفي التجربة قيس الصوت الواصل إلى متصفح الاستشاري فوُجد يزداد ما دامت السمّاعة تُرسَل، واختفت المربّعة عنده بعد <b>إيقاف</b>.</p>
  <figure><img src="img/192-simsteth-consultant.png" alt=""><figcaption><span class="fn">الشكل 133</span>عند الاستشاري: مربّعة «سمّاعة محاكاة» بجانب كاميرا الغرفة. (صورة الكاميرا من ملف فيديو في متصفح الاختبار.)</figcaption></figure>
  <figure><img src="img/193-simsteth-hospital.png" alt=""><figcaption><span class="fn">الشكل 134</span>في جهة المستشفى: «أنت · سمّاعة محاكاة» بين المصادر المُرسَلة.</figcaption></figure>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>المريض</dt><dd>خالد عبد الرحمن · MRN-100003 (بيانات اختبار)</dd>
    <dt>الاستشاري</dt><dd>د. كلاوس فيبر · أمراض القلب · ألمانيا</dd>
    <dt>المشاركة</dt><dd>من 2026-12-20 إلى 2026-12-27</dd>
    <dt>الفحص</dt><dd>بدأ 2026-12-22 11:22</dd>
    <dt>أجهزة المحاكاة</dt><dd>SIM-MON-1 · SIM-LAB-1 · SIM-ECG-1</dd>
    <dt>المراقبة الحية</dt><dd>نبض 75 · أكسجين 99% · تنفس 17</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">In</span> <span class="xref" data-ref="extconsult">Chapter 31</span> a patient's file was shared with a consultant abroad, to read and write an opinion. This chapter goes on from there: the consultant examines the patient live, by picture and sound, and sees beside the camera the exam devices' screens, the digital stethoscope's sound and the bedside monitor's waveforms. The devices' results reach the patient's file in the hospital, and the consultant reads them there too. The connection runs directly between the two sides; the video does not pass through the server and is not kept.</p>
  <h3>Starting the exam in the hospital</h3>
  <p>In <b>Clinics › External consultants</b>, on the <b>Shared patients</b> tab, each live share has a <b>Start a remote exam</b> button. The button does not show for a share that has ended or been revoked, nor for a stopped consultant.</p>
  <figure><img src="img/en/139-exam-shared-patients.png" alt=""><figcaption><span class="fn">Figure 116.</span>Shared patients: a running exam shows its «Join the exam» button.</figcaption></figure>
  <p>On pressing it the system asks, naming the patient and the consultant: "Start a remote exam for Khaled Abdelrahman with Dr. Klaus Weber? The consultant can join it from their portal." After the confirmation the exam room opens, and the button on the list reads «Join the exam» while the exam runs.</p>
  <figure><img src="img/en/140-exam-start-confirm.png" alt=""><figcaption><span class="fn">Figure 117.</span>The start confirmation names the patient and the consultant. (The Arabic screen.)</figcaption></figure>
  <h3>The consultant joins from their portal</h3>
  <p>The consultant signs in to their portal as in <span class="xref" data-ref="extconsult">Chapter 31</span> and finds, under <b>My shared patients</b>, a <b>Join the exam</b> button beside the patient. They see it only for a patient shared with them while the share is live; when the share ends, the exam ends with it.</p>
  <figure><img src="img/en/141-exam-consultant-join.png" alt=""><figcaption><span class="fn">Figure 118.</span>The consultant's portal: the join button beside the patient.</figcaption></figure>
  <h3>The exam room and its devices</h3>
  <p>The room shows the chosen source large, with a small tile under it for every other source (a click brings it up), and the connection state on top. On the hospital's side the <b>Exam devices</b> card offers each device its own way in:</p>
  <ul>
    <li><b>Device screen</b>: <b>Share the screen</b> shares the screen of the computer attached to the device, such as the ECG or the ultrasound.</li>
    <li><b>Device video</b>: the device's own video output through a capture card, which the browser lists as a camera; it is picked from the list and sent with <b>Send</b>.</li>
    <li><b>Digital stethoscope</b>: a sound channel of its own, with the voice filters off so heart and lung sounds are not cut.</li>
  </ul>
  <p>Each source reaches the consultant as its own picture or sound beside the room camera. The picture shows the device screen, the room camera and the stethoscope being sent, with the consultant connected.</p>
  <figure><img src="img/en/142-exam-room-devices.png" alt=""><figcaption><span class="fn">Figure 119.</span>The hospital's exam room: the consultant connected, the device screen and stethoscope sent. (The green picture is the test browser's fake camera.)</figcaption></figure>
  <p>A notice shows in the picture: no relay (TURN) server is set in the call settings, so a consultant outside the hospital network may not connect. IT sets it in <b>Communication › Call settings</b>, and the notice goes once it is set.</p>
  <p>The hospital's doctor ends the exam for both sides with the red button, after a confirmation; the consultant only leaves and cannot end it. The exam also ends by itself when the patient's share ends.</p>
  <h3>Simulated devices for demonstrations</h3>
  <p>To show the exam with its devices without a real device, an interface is added in <b>Diagnostics › Machine interfaces</b> with <b>Add an interface</b>, with the switch <b>Simulated device, for demonstrations</b> on, and its kind chosen: bedside monitors, lab results or ECG machines.</p>
  <figure><img src="img/en/143-sim-new-interface.png" alt=""><figcaption><span class="fn">Figure 120.</span>Adding a simulated bedside monitor, the switch on.</figcaption></figure>
  <p>The exam room then shows a <b>Simulated devices</b> card, with a <b>Send a reading</b> button for each device. The system asks before sending: "Send a simulated reading about this patient?". The message takes the same receive path as a real device's:</p>
  <ul>
    <li><b>Bedside monitor</b>: a set of vital signs for the patient's bed, waiting for the nurse like a real monitor's. It is refused when the patient is not admitted.</li>
    <li><b>Laboratory analyser</b>: the results of the patient's test waiting in the laboratory after its specimen was collected; they stay awaiting verification.</li>
    <li><b>ECG cart</b>: the measurements of the ECG requested for the patient; the cardiologist still reports it.</li>
  </ul>
  <figure><img src="img/en/144-sim-send-confirm.png" alt=""><figcaption><span class="fn">Figure 121.</span>The confirmation before a simulated device sends a reading.</figcaption></figure>
  <p>Everything a simulated device sends is marked «Simulated device» wherever it shows. Both sides see the results in the <b>Results during this exam</b> card: what the devices sent to the patient's file since the exam began.</p>
  <figure><img src="img/en/145-sim-consultant-results.png" alt=""><figcaption><span class="fn">Figure 122.</span>The results as the consultant sees them in the portal, each marked as from a simulated device.</figcaption></figure>
  <h3>The live monitor</h3>
  <p>Both sides of the room have a <b>Live monitor</b> card: the patient's bedside monitor as it draws now, the ECG (II), the oxygen saturation curve (Pleth) and the respiration (Resp), with the heart rate, SpO₂ and respiratory rate beside them. Monitors send their waveforms on the same path as their vital signs, and the system tells a waveform message from a set of readings. The waveforms are shown live and are not kept in the file, nor added to the readings the nurse accepts.</p>
  <figure><img src="img/en/146-wave-waiting.png" alt=""><figcaption><span class="fn">Figure 123.</span>The live monitor before a stream: «No monitor is streaming».</figcaption></figure>
  <p>For a demonstration, the hospital's side has a <b>Stream from the simulated monitor</b> button, shown when a simulated monitor has been added. Pressing it turns the state to «Streaming now» and the traces sweep left to right as on the monitor; <b>Stop the stream</b> brings the state back to «No monitor is streaming» within seconds.</p>
  <figure><img src="img/en/147-wave-live-hospital.png" alt=""><figcaption><span class="fn">Figure 124.</span>The live monitor on the hospital's side during a stream.</figcaption></figure>
  <p>The consultant sees the same traces in the portal at the same moment, while the exam runs and the patient's share is live.</p>
  <figure><img src="img/en/148-wave-live-consultant.png" alt=""><figcaption><span class="fn">Figure 125.</span>The same traces on the consultant's portal.</figcaption></figure>
  <p>In the trial no reading was added to the nurse's list during the stream, and the interface log kept one line per stream saying it began.</p>
  <h3>Snapshots of the exam on the patient's record</h3>
  <p>During the exam a still of the <b>device screen</b> or the <b>device video</b> can be kept on the patient's record, in the File Manager. It is always taken on the hospital side, from the source itself at its full size, not from the compressed picture the consultant receives. The room camera is never a snapshot: it shows the patient, and a photo of the patient has its own consent and path.</p>
  <p>In the <b>Exam devices</b> card a <b>Snapshot</b> button appears beside each source while it is being sent.</p>
  <figure><img src="img/en/155-snap-device-button.png" alt=""><figcaption><span class="fn">Figure 126.</span>The device video is being sent, with its «Snapshot» button. (The device's name in the list is the test browser's video file.)</figcaption></figure>
  <p>Pressing <b>Snapshot</b> asks: «Keep a snapshot of Device video on the patient's record?». After <b>Confirm</b> it is kept and appears under <b>Snapshots of this exam</b>.</p>
  <figure><img src="img/en/156-snap-keep-confirm.png" alt=""><figcaption><span class="fn">Figure 127.</span>The confirmation before a snapshot of the device video is kept.</figcaption></figure>
  <p>The consultant keeps nothing; they ask. When their large picture is a device, an <b>Ask for a snapshot</b> button appears.</p>
  <figure><img src="img/en/157-snap-consultant-ask.png" alt=""><figcaption><span class="fn">Figure 128.</span>The consultant's side: the device video large, with «Ask for a snapshot». (The ultrasound picture is a simulated test device.)</figcaption></figure>
  <p>The hospital doctor is then asked: «The consultant asks for a snapshot of Device video: keep it on the patient's record?». The treating doctor decides.</p>
  <figure><img src="img/en/158-snap-doctor-asked.png" alt=""><figcaption><span class="fn">Figure 129.</span>The consultant's ask as it reaches the hospital doctor.</figcaption></figure>
  <p>Both sides see the exam's snapshots as thumbnails above the results; a click opens one at its full size. The consultant opens them while the patient's share is live.</p>
  <figure><img src="img/en/159-snap-list.png" alt=""><figcaption><span class="fn">Figure 130.</span>«Snapshots of this exam» on the hospital's side.</figcaption></figure>
  <h3>The simulated stethoscope</h3>
  <p>For a demonstration without a digital stethoscope, the <b>Simulated devices</b> card has a <b>Simulated stethoscope</b> row. The hospital's browser makes one heartbeat, with its first and second sounds, and repeats it at the simulated monitor's rate, or 72 a minute when the monitor is not streaming, and sends it as a sound channel of its own, as a real stethoscope is sent. Nothing of this sound is kept on the patient's record.</p>
  <figure><img src="img/en/190-simsteth-card.png" alt=""><figcaption><span class="fn">Figure 131.</span>The «Simulated devices» card with its «Simulated stethoscope» row.</figcaption></figure>
  <p>Pressing <b>Send</b> starts the sound, and the button becomes <b>Stop</b>.</p>
  <figure><img src="img/en/191-simsteth-sending.png" alt=""><figcaption><span class="fn">Figure 132.</span>The simulated stethoscope is being sent; the button reads «Stop».</figcaption></figure>
  <p>The consultant sees a tile of its own, <b>Simulated stethoscope</b>, beside the room camera, and hears the heart through it. In the trial the sound reaching the consultant's browser was measured and kept growing while the stethoscope was sent; after <b>Stop</b> the consultant's tile went.</p>
  <figure><img src="img/en/192-simsteth-consultant.png" alt=""><figcaption><span class="fn">Figure 133.</span>The consultant's side: the «Simulated stethoscope» tile beside the room camera. (The camera picture is a video file in the test browser.)</figcaption></figure>
  <figure><img src="img/en/193-simsteth-hospital.png" alt=""><figcaption><span class="fn">Figure 134.</span>The hospital's side: «You · Simulated stethoscope» among the sources being sent.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Patient</dt><dd>Khaled Abdelrahman · MRN-100003 (test data)</dd>
    <dt>Consultant</dt><dd>Dr. Klaus Weber · Cardiology · Germany</dd>
    <dt>Share</dt><dd>2026-12-20 to 2026-12-27</dd>
    <dt>Exam</dt><dd>started 2026-12-22 11:22</dd>
    <dt>Simulated devices</dt><dd>SIM-MON-1 · SIM-LAB-1 · SIM-ECG-1</dd>
    <dt>Live monitor</dt><dd>HR 75 · SpO₂ 99% · RR 17</dd>
  </dl></aside>
'''
