ID = 'ch25'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الرابع والعشرون', 'CHAPTER TWENTY-FOUR', 'Chapter 24'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: الطوارئ، مريض بإنتان تصل به سيارة الإسعاف', 'Case three: the emergency department, a septic patient by ambulance'
AR_TOC, EN_TOC = 'الحالة الثالثة: الطوارئ', 'Case three: the emergency department'
AR_RUN, EN_RUN = 'الفصل الرابع والعشرون · الطوارئ', 'Chapter 24 · The emergency department'
AR_PATH = 'الطريق: <b>الطوارئ ← لوحة الطوارئ</b>'
EN_PATH = 'The way: <b>Emergency › Emergency board</b>'
AR = '''
  <p class="open"><span class="w">تبدأ</span> الحالة الثالثة قبل أن يصل المريض: تتصل سيارة إسعاف بالقسم وهي في الطريق، فيُسجَّل إنذار مسبق بما تنقله. ثم يصل المريض فيُستقبل، ويُربط بملفه، ويُفرز، ويوضع في مكان، ويسير مسار الإنتان بخطواته المحسوبة من لحظة وصوله، حتى يأخذه الطبيب ويقرر تنويمه. والمريض هنا أحمد محمود سالم (MRN-100030)، رجل في الحادية والأربعين، وفي ملفه حساسية من البنسلين.</p>
  <h3>الإنذار المسبق</h3>
  <p>في لوحة الطوارئ بطاقة <b>سيارات إسعاف في الطريق</b>، وفيها زر <b>إنذار مسبق</b>. ويُكتب فيه وقت الوصول المتوقع، ورقم السيارة أو الوحدة، والشكوى، والعمر، والنوع، وتقدير المسعفين لمستوى الفرز، والمسار الحرج إن كان للحالة مسار. وهنا أبلغت سيارة الإسعاف 21 عن رجل في الحادية والأربعين به حمى وقشعريرة وهبوط في الضغط منذ يومين مع حرقة في البول، بتقدير ESI 2، على مسار الإنتان.</p>
  <figure><img src="img/77-case3-prealert.png" alt=""><figcaption><span class="fn">الشكل 54</span>الإنذار المسبق: الوقت المتوقع، والسيارة، والشكوى، والعمر والنوع، وتقدير الفرز، والمسار.</figcaption></figure>
  <p>وتظهر السيارة في البطاقة بوقتها المتوقع حتى تصل، ومعها زرّان: <b>حضر</b> و<b>إلغاء</b>.</p>
  <figure><img src="img/78-case3-onroad.png" alt=""><figcaption><span class="fn">الشكل 55</span>سيارة الإسعاف في الطريق: وقتها المتوقع، والشكوى، وتقدير الفرز، والمسار.</figcaption></figure>
  <h3>الاستقبال وربط الملف</h3>
  <p>فإذا وصلت السيارة ضُغط <b>حضر</b>، ففتح النظام زيارة طوارئ برقمها (<span class="ltr">ER-000009</span>) وسجّل وقت الوصول الفعلي، وبدأ مسار الإنتان من ذلك الوقت لا من وقت الإنذار. ولأن المريض لم يُعرف بعد دخل اللوحة باسم مؤقت من بيانات الإنذار: «♂ 41 إسعاف 21».</p>
  <p>ولما عُرف المريض فُتحت بطاقته من اللوحة، وفي آخرها <b>تعريف المريض</b>: يُبحث بالاسم أو برقم الملف، ثم يُضغط <b>ربط الملف</b>، فيسأل النظام قبل الربط، ثم تحمل الزيارة اسم المريض وصورته وحساسيته.</p>
  <figure><img src="img/79-case3-identify.png" alt=""><figcaption><span class="fn">الشكل 56</span>ربط زيارة الطوارئ بملف المريض بعد أن عُرف.</figcaption></figure>
  <h3>الفرز</h3>
  <p>وفي أعلى البطاقة الفرز: مستوى ESI من 1 (الأخطر) إلى 5، والعلامات الحيوية، ودرجة الألم، وملاحظة الفرز. وإذا كانت العلامات في منطقة الخطر نبّه النظام تحت الحقول إلى المستوى الذي تستحقه. وكان الضغط هنا 88/54، والنبض 118، والتنفس 24، والحرارة 39.2، والأكسجين 94%، والألم 4، فاختير ESI 2 وضُغط <b>حفظ الفرز</b>.</p>
  <figure><img src="img/80-case3-triage.png" alt=""><figcaption><span class="fn">الشكل 57</span>الفرز: المستوى، والعلامات الحيوية، والألم، والملاحظة، وتنبيه منطقة الخطر تحت الحقول.</figcaption></figure>
  <h3>المكان</h3>
  <p>ثم يُختار للمريض مكان من أماكن القسم ويُضغط <b>وضع في المكان</b>، ويسأل النظام قبل الحفظ. والمكان المشغول يظهر في القائمة بأنه مشغول ولا يقبله النظام. ووُضع المريض في <b>A2 · حادة 2</b>، فظهر على اللوحة في عمود <b>انتظار الطبيب</b> بمكانه وعلاماته الحيوية، وتحتها شارة «علامات في منطقة الخطر»، وحساسيته من البنسلين بالأحمر.</p>
  <figure><img src="img/81-case3-board.png" alt=""><figcaption><span class="fn">الشكل 58</span>لوحة الطوارئ بأعمدتها: الفرز، وانتظار الطبيب، وتحت العلاج، والملاحظة؛ والمريض في انتظار الطبيب بمكانه A2.</figcaption></figure>
  <h3>مسار الإنتان</h3>
  <p>في بطاقة <b>المسارات الحرجة زمنيًا</b> يظهر المريض بمساره وخطواته، ولكل خطوة هدف زمني من لحظة الوصول: قياس اللاكتات، ومزارع الدم قبل المضاد، وإعطاء المضاد الحيوي في الساعة الأولى، والسوائل 30 مل/كغ في الساعات الثلاث الأولى. والخطوة التي فات وقتها تظهر بالأحمر. فإذا ضُغطت خطوة سأل النظام: <b>تم الآن</b>، أو <b>غير مطلوبة</b> مع ذكر السبب. وأُنجزت الخطوات الأربع هنا بعد 54 دقيقة من الوصول، فظهرت كلها في وقتها.</p>
  <figure><img src="img/82-case3-pathway.png" alt=""><figcaption><span class="fn">الشكل 59</span>مسار الإنتان: الخطوات الأربع منجزة، وأمام كل منها الدقائق من لحظة الوصول.</figcaption></figure>
  <h3>الطبيب والقرار</h3>
  <p>ثم يُختار الطبيب في البطاقة ويُضغط <b>تحت العلاج</b>، فيسأل النظام قبل النقل، ويسجّل وقت رؤية الطبيب. وأخذ المريضَ هنا د. خالد حسن. والوقت من الباب إلى الطبيب يُقاس في أعلى اللوحة مقابل هدف ثلاثين دقيقة، وكان في هذه الحالة 56 دقيقة فظهر بالأحمر. ولما استقر الضغط بعد السوائل نُقل المريض إلى <b>القرار</b>.</p>
  <figure><img src="img/83-case3-doctor.png" alt=""><figcaption><span class="fn">الشكل 60</span>اختيار الطبيب ونقل المريض إلى «تحت العلاج».</figcaption></figure>
  <p>وفي أسفل البطاقة <b>النتيجة</b>: خروج، أو تنويم، أو تحويل لمنشأة أخرى، أو مغادرة دون رؤية الطبيب، أو وفاة، ومعها ملاحظة. واختير هنا <b>تنويم</b>، وكُتب أن الإنتان مصدره المسالك البولية، وأن الضغط تحسّن بعد السوائل، وأن المريض يُنوَّم في الباطنة على مضاد من غير البنسلين. ثم ضُغط <b>إغلاق الزيارة</b> وأُكّد، فخرج المريض من اللوحة وأُخلي مكانه. والنتيجة هنا تسجّل قرار القسم فقط؛ أما التنويم نفسه فيكون من شاشة التنويم، وهو موضوع الفصل التالي.</p>
  <figure><img src="img/84-case3-close.png" alt=""><figcaption><span class="fn">الشكل 61</span>نتيجة الزيارة «تنويم» وملاحظتها قبل إغلاق الزيارة.</figcaption></figure>
  <figure><img src="img/85-case3-after.png" alt=""><figcaption><span class="fn">الشكل 62</span>اللوحة بعد إغلاق الزيارة: خرج المريض منها، والوقت من الباب إلى الطبيب 56 دقيقة مقابل هدف 30.</figcaption></figure>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الإنذار</dt><dd>إسعاف 21 · رجل 41 سنة · ESI 2 · مسار الإنتان</dd>
    <dt>الزيارة</dt><dd><span class="ltr">ER-000009</span> · ربطت بالملف <span class="ltr">MRN-100030</span></dd>
    <dt>الفرز</dt><dd>ESI 2 · الضغط 88/54 · النبض 118 · التنفس 24 · الحرارة 39.2 · الأكسجين 94% · الألم 4</dd>
    <dt>المكان</dt><dd>A2 · حادة 2</dd>
    <dt>المسار</dt><dd>اللاكتات، والمزارع، والمضاد، والسوائل: كلها بعد 54 دقيقة</dd>
    <dt>الطبيب</dt><dd>د. خالد حسن · من الباب إلى الطبيب 56 دقيقة</dd>
    <dt>النتيجة</dt><dd>تنويم</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">Case</span> three starts before the patient arrives: an ambulance calls the department on the way, and a pre-alert records what it is bringing. Then the patient arrives and is received, linked to their file, triaged and put in a bay, and the sepsis pathway runs its steps, each timed from the moment of arrival, until a doctor takes the patient and decides to admit them. The patient is Ahmed Mahmoud Salem (MRN-100030), a man of forty-one whose file records a penicillin allergy.</p>
  <h3>The pre-alert</h3>
  <p>The emergency board has an <b>Ambulances on the way</b> card with a <b>Pre-alert</b> button. It takes the expected arrival time, the ambulance or unit, the complaint, the age, the sex, the crew's estimate of the triage level, and the time-critical pathway if the case has one. Here ambulance 21 reported a man of forty-one with two days of fever, chills and low blood pressure, and burning on urination, estimated ESI 2, on the sepsis pathway.</p>
  <figure><img src="img/en/77-case3-prealert.png" alt=""><figcaption><span class="fn">Figure 54.</span>The pre-alert: expected time, ambulance, complaint, age and sex, the triage estimate and the pathway.</figcaption></figure>
  <p>The ambulance stays on the card with its expected time until it arrives, with two buttons: <b>Arrived</b> and <b>Cancel</b>.</p>
  <figure><img src="img/en/78-case3-onroad.png" alt=""><figcaption><span class="fn">Figure 55.</span>The ambulance on the way: its expected time, the complaint, the triage estimate and the pathway.</figcaption></figure>
  <h3>Receiving the patient and linking the file</h3>
  <p>When the ambulance arrives, <b>Arrived</b> is pressed. The system opens an emergency visit with its number (<span class="ltr">ER-000009</span>), records the real arrival time, and starts the sepsis pathway from that time, not from the time of the alert. As the patient is not yet identified, they join the board under a temporary name taken from the alert: "♂ 41 Ambulance 21".</p>
  <p>Once the patient is identified, their card is opened from the board. At its foot is <b>Identify the patient</b>: the patient is searched by name or file number and <b>Link the file</b> is pressed. The system asks before linking, and the visit then carries the patient's name, photo and allergy.</p>
  <figure><img src="img/en/79-case3-identify.png" alt=""><figcaption><span class="fn">Figure 56.</span>Linking the emergency visit to the patient's file once they are identified. (The Arabic screen.)</figcaption></figure>
  <h3>Triage</h3>
  <p>The top of the card is the triage: the ESI level from 1 (most urgent) to 5, the vital signs, the pain score and a triage note. When the vital signs are in the danger zone, the system warns under the fields which level they call for. Here the blood pressure was 88/54, the pulse 118, the breathing rate 24, the temperature 39.2, the oxygen 94% and the pain 4, so ESI 2 was chosen and <b>Save triage</b> pressed.</p>
  <figure><img src="img/en/80-case3-triage.png" alt=""><figcaption><span class="fn">Figure 57.</span>Triage: the level, the vital signs, the pain, the note, and the danger-zone warning under the fields. (The Arabic screen.)</figcaption></figure>
  <h3>The bay</h3>
  <p>Next a bay is chosen and <b>Place in bay</b> pressed; the system asks before saving. A bay in use is marked as such in the list and the system refuses it. The patient was put in <b>A2 · Acute 2</b>, and appeared on the board in the <b>Waiting for doctor</b> column with the bay and vital signs, a "danger-zone vitals" badge, and the penicillin allergy in red.</p>
  <figure><img src="img/en/81-case3-board.png" alt=""><figcaption><span class="fn">Figure 58.</span>The emergency board and its columns: triage, waiting for doctor, in treatment and observation; the patient waits for the doctor in bay A2. (The Arabic screen.)</figcaption></figure>
  <h3>The sepsis pathway</h3>
  <p>The <b>Time-critical pathways</b> card shows the patient with their pathway and its steps, each with a target from the moment of arrival: measure the lactate, take blood cultures before the antibiotic, give the antibiotic within the first hour, and give 30 ml/kg of fluids within the first three hours. A step past its time shows in red. Pressing a step asks: <b>Done now</b>, or <b>Not indicated</b> with a reason. All four steps were done here 54 minutes after arrival, so all show as on time.</p>
  <figure><img src="img/en/82-case3-pathway.png" alt=""><figcaption><span class="fn">Figure 59.</span>The sepsis pathway: all four steps done, each with its minutes from arrival.</figcaption></figure>
  <h3>The doctor and the decision</h3>
  <p>Next the doctor is chosen on the card and <b>In treatment</b> pressed; the system asks before the move and records when the doctor saw the patient. Dr. Khaled Hassan took this patient. The time from the door to the doctor is measured at the top of the board against a thirty-minute target; in this case it was 56 minutes, so it shows in red. Once the blood pressure had settled with the fluids, the patient was moved to <b>Disposition</b>.</p>
  <figure><img src="img/en/83-case3-doctor.png" alt=""><figcaption><span class="fn">Figure 60.</span>Choosing the doctor and moving the patient to "In treatment". (The Arabic screen.)</figcaption></figure>
  <p>At the foot of the card is the <b>Outcome</b>: discharged, admitted, transferred, left without being seen, or deceased, with a note. <b>Admitted</b> was chosen here, with a note that the sepsis came from the urinary tract, that the blood pressure improved with the fluids, and that the patient is admitted to internal medicine on an antibiotic other than penicillin. <b>Close the visit</b> was then pressed and confirmed: the patient left the board and the bay was freed. The outcome records the department's decision only; the admission itself is made in the admissions screen, the subject of the next chapter.</p>
  <figure><img src="img/en/84-case3-close.png" alt=""><figcaption><span class="fn">Figure 61.</span>The outcome "Admitted" and its note before the visit is closed. (The Arabic screen.)</figcaption></figure>
  <figure><img src="img/en/85-case3-after.png" alt=""><figcaption><span class="fn">Figure 62.</span>The board after the visit is closed: the patient has left it, and door-to-doctor reads 56 minutes against a target of 30.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Pre-alert</dt><dd>Ambulance 21 · man, 41 · ESI 2 · sepsis pathway</dd>
    <dt>Visit</dt><dd><span class="ltr">ER-000009</span> · linked to <span class="ltr">MRN-100030</span></dd>
    <dt>Triage</dt><dd>ESI 2 · BP 88/54 · pulse 118 · breathing 24 · temperature 39.2 · oxygen 94% · pain 4</dd>
    <dt>Bay</dt><dd>A2 · Acute 2</dd>
    <dt>Pathway</dt><dd>lactate, cultures, antibiotic and fluids: all at 54 minutes</dd>
    <dt>Doctor</dt><dd>Dr. Khaled Hassan · door to doctor 56 minutes</dd>
    <dt>Outcome</dt><dd>Admitted</dd>
  </dl></aside>
'''
